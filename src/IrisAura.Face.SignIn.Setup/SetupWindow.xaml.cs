using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace IrisAura.Face.SignIn.Setup;

/// <summary>
/// The setup steps (ADR 0019): welcome → face scan (the service enrols from the camera) → account (password checked by
/// Windows, then sealed by the service) → live test → done. Everything goes through the face service's admin pipe; this
/// window stores nothing itself and never logs the password. Exit code 0 only after a successful test.
/// </summary>
public partial class SetupWindow : Window
{
    private enum Step
    {
        Welcome,
        Face,
        Account,
        Test,
        Done,
    }

    private Step _step = Step.Welcome;
    private bool _busy;
    private bool _faceSaved;
    private bool _tested;
    private bool _finished;

    public SetupWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await CheckServiceAsync();
        Closed += (_, _) =>
        {
            if (!_finished)
            {
                Application.Current.Shutdown(1);
            }
        };
    }

    private bool _serviceRunning;

    private void ShowRecoveryKit()
    {
        var admins = RecoveryChecks.OtherAdministrators();
        AdminStatus.Text = admins.Count > 0
            ? $"✓ Second administrator: {string.Join(", ", admins)} (keep its password)."
            : "Optional: a second administrator account is a spare way in if your own sign-in ever has a problem. Face sign-in does not need it.";
        CreateAdminButton.Visibility = admins.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        var encrypted = RecoveryChecks.SystemDriveEncrypted();
        BitLockerStatus.Text = encrypted switch
        {
            true => "Drive C: is encrypted. Save the BitLocker recovery key outside this PC (needed for Windows Recovery).",
            false => "✓ Drive C: is not encrypted (no recovery key needed).",
            _ => "Save your BitLocker recovery key outside this PC if drive C: is encrypted.",
        };
        RecoveryKeyButton.Visibility = encrypted == false ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnRiskChanged(object sender, RoutedEventArgs e) =>
        NextButton.IsEnabled = _step != Step.Welcome || (_serviceRunning && RiskBox.IsChecked == true);

    private void OnRecoveryKey(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://account.microsoft.com/devices/recoverykey") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, "Open https://account.microsoft.com/devices/recoverykey in a browser.", "IrisAura face sign-in");
        }
    }

    private void OnCreateAdmin(object sender, RoutedEventArgs e)
    {
        var dialog = new CreateAdminWindow { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            ShowRecoveryKit();
        }
    }

    private async Task CheckServiceAsync()
    {
        ShowRecoveryKit();
        NextButton.IsEnabled = false;
        var status = (await SignInAdminClient.SendAsync("STATUS", _ => { })).LastOrDefault() ?? string.Empty;
        if (!status.StartsWith("STATUS", StringComparison.Ordinal))
        {
            ShowWelcomeProblem("The IrisAura face service is not running. Reinstall IrisAura (the MSI starts it) or restart the PC, then open this window again.");
            NextButton.IsEnabled = false;
            return;
        }

        _serviceRunning = true;
        NextButton.IsEnabled = RiskBox.IsChecked == true;

        if (status.Contains("enrolled=yes", StringComparison.Ordinal))
        {
            EraseButton.Visibility = Visibility.Visible;
            ShowWelcomeProblem("Face sign-in is already set up. Continue to scan your face again and update the password, or erase it.");
        }
    }

    private void ShowWelcomeProblem(string text) =>
        WelcomePanel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Aura.Cyan"),
            Margin = new Thickness(0, 6, 0, 0),
        });

    private async void OnNext(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        switch (_step)
        {
            case Step.Welcome:
                Go(Step.Face);
                await ScanFaceAsync();
                break;
            case Step.Face when _faceSaved:
                Go(Step.Account);
                break;
            case Step.Face:
                await ScanFaceAsync();
                break;
            case Step.Account:
                await SavePasswordAsync();
                break;
            case Step.Test when _tested:
                try
                {
                    Installation.RegisterTile(AppContext.BaseDirectory, System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value); // the tile appears only now, as this user's sign-in option
                    Go(Step.Done);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    TestStatus.Text = $"Face sign-in works, but the lock-screen tile could not be added ({ex.GetType().Name}).";
                }

                break;
            case Step.Test:
                await TestAsync();
                break;
            case Step.Done:
                _finished = true;
                Application.Current.Shutdown(0);
                break;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private async void OnErase(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Erase your face and the stored password? The IrisAura Face tile will then say face sign-in is not set up.",
                "IrisAura face sign-in", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            Installation.UnregisterTile(); // the tile goes first
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }

        var reply = (await SignInAdminClient.SendAsync("REMOVE", _ => { })).LastOrDefault() ?? string.Empty;
        MessageBox.Show(this, reply.StartsWith("OK", StringComparison.Ordinal) ? "Erased." : "The face service did not answer.", "IrisAura face sign-in");
        EraseButton.Visibility = Visibility.Collapsed;
    }

    private void Go(Step step)
    {
        _step = step;
        WelcomePanel.Visibility = step == Step.Welcome ? Visibility.Visible : Visibility.Collapsed;
        FacePanel.Visibility = step == Step.Face ? Visibility.Visible : Visibility.Collapsed;
        AccountPanel.Visibility = step == Step.Account ? Visibility.Visible : Visibility.Collapsed;
        TestPanel.Visibility = step == Step.Test ? Visibility.Visible : Visibility.Collapsed;
        DonePanel.Visibility = step == Step.Done ? Visibility.Visible : Visibility.Collapsed;
        EraseButton.Visibility = Visibility.Collapsed;
        (StepText.Text, TitleText.Text, NextButton.Content) = step switch
        {
            Step.Face => ("Step 2 of 4", "Scan your face", "Continue"),
            Step.Account => ("Step 3 of 4", "Your Windows account", "Save"),
            Step.Test => ("Step 4 of 4", "Test face sign-in", "Test"),
            Step.Done => ("Done", "All set", "Finish"),
            _ => ("Step 1 of 4", "Set up face sign-in", "Get started"),
        };
        CancelButton.Visibility = step == Step.Done ? Visibility.Collapsed : Visibility.Visible;
        SetMark(step == Step.Done ? MarkState.Matched : MarkState.Idle);
        if (step == Step.Account)
        {
            var (domain, user) = SignInAdminClient.SuggestAccount();
            AccountBox.Text = domain == "MicrosoftAccount" ? user : $"{domain}\\{user}";
            PasswordBox.Focus();
        }
    }

    private async Task ScanFaceAsync()
    {
        _busy = true;
        NextButton.IsEnabled = false;
        FaceProgress.Value = 0;
        FaceStatus.Text = "Starting the camera…";
        SetMark(MarkState.Scanning);
        var lines = await SignInAdminClient.SendAsync("ENROL", line => Dispatcher.Invoke(() =>
        {
            if (line.StartsWith("PROGRESS ", StringComparison.Ordinal))
            {
                var parts = line.Split(' ');
                FaceProgress.Maximum = double.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
                FaceProgress.Value = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                FaceStatus.Text = $"{parts[1]} of {parts[2]} views";
            }
        }));
        var result = lines.LastOrDefault() ?? "ERR The face service did not answer.";
        _faceSaved = result.StartsWith("OK", StringComparison.Ordinal);
        FaceStatus.Text = _faceSaved ? "Your face is saved." : result.Replace("ERR ", string.Empty, StringComparison.Ordinal);
        SetMark(_faceSaved ? MarkState.Matched : MarkState.Failed);
        NextButton.Content = _faceSaved ? "Continue" : "Try again";
        NextButton.IsEnabled = true;
        _busy = false;
    }

    private async Task SavePasswordAsync()
    {
        var typed = AccountBox.Text.Trim();
        if (typed.Length == 0 || PasswordBox.SecurePassword.Length == 0)
        {
            AccountStatus.Text = "Enter the account and its password.";
            return;
        }

        var (domain, user) = typed.Contains('@', StringComparison.Ordinal) ? ("MicrosoftAccount", typed)
            : typed.Contains('\\', StringComparison.Ordinal) ? (typed.Split('\\')[0], typed.Split('\\')[1])
            : (Environment.MachineName, typed);
        _busy = true;
        NextButton.IsEnabled = false;
        AccountStatus.Text = "Checking the password with Windows…";
        var request = $"PASSWORD {Protocol.B64(domain)} {Protocol.B64(user)} {Protocol.B64(PasswordBox.Password)}";
        PasswordBox.Clear();
        var result = (await SignInAdminClient.SendAsync(request, _ => { })).LastOrDefault() ?? "ERR The face service did not answer.";
        request = string.Empty;
        _busy = false;
        NextButton.IsEnabled = true;
        if (result.StartsWith("OK", StringComparison.Ordinal))
        {
            Go(Step.Test);
        }
        else
        {
            AccountStatus.Text = result.Replace("ERR ", string.Empty, StringComparison.Ordinal);
        }
    }

    private async Task TestAsync()
    {
        _busy = true;
        NextButton.IsEnabled = false;
        TestTitle.Text = "Look at the camera";
        TestStatus.Text = "Checking…";
        SetMark(MarkState.Scanning);
        var result = (await SignInAdminClient.SendAsync("TEST", _ => { })).LastOrDefault() ?? string.Empty;
        _tested = result == "RESULT Match";
        SetMark(_tested ? MarkState.Matched : MarkState.Failed);
        (TestTitle.Text, TestStatus.Text) = result switch
        {
            "RESULT Match" => ("Recognised", "Face sign-in works. Choose Continue."),
            "RESULT NoMatch" => ("Not recognised", "Try again in better light, facing the camera. If it keeps failing, go back by closing this window and run setup again."),
            "RESULT NoFace" => ("No face seen", "Sit closer, in good light, facing the camera, and test again."),
            _ => ("Camera not available", "Close apps that use the camera and test again."),
        };
        NextButton.Content = _tested ? "Continue" : "Test again";
        NextButton.IsEnabled = true;
        _busy = false;
    }

    private enum MarkState
    {
        Idle,
        Scanning,
        Matched,
        Failed,
    }

    /// <summary>The face mark: Frost at rest, a sweeping Aura ring while scanning, a cyan check on success, Aura.Error on failure.</summary>
    private void SetMark(MarkState state)
    {
        var scanning = state == MarkState.Scanning;
        Sweep.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        SweepRotate.BeginAnimation(RotateTransform.AngleProperty, scanning
            ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = RepeatBehavior.Forever }
            : null);
        Ring.Opacity = state == MarkState.Matched ? 1 : 0.35;
        var brackets = (Brush)FindResource(state switch
        {
            MarkState.Matched => "Aura.Cyan",
            MarkState.Failed => "Aura.Error",
            _ => "Aura.Frost",
        });
        Brackets.Stroke = brackets;
        Person.Visibility = state == MarkState.Matched ? Visibility.Collapsed : Visibility.Visible;
        Person.Fill = state == MarkState.Failed ? brackets : (Brush)FindResource("Aura.Frost");
        CheckMark.Visibility = state == MarkState.Matched ? Visibility.Visible : Visibility.Collapsed;
    }
}
