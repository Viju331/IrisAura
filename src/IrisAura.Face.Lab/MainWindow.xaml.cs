using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using IrisAura.Face.Camera;
using IrisAura.Face.Core;
using IrisAura.Face.Security;

namespace IrisAura.Face.Lab;

/// <summary>
/// Face Lab main window: consent, camera diagnostics, live preview, guided enrolment, self-check and erase
/// (BLUEPRINT §7.6). The preview is mirrored like a mirror; frames are never saved.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ConsentStore _consent = new();
    private readonly TemplateVault _vault = new();
    private readonly List<Ellipse> _landmarks = [];
    private FaceSession? _session;
    private WriteableBitmap? _bitmap;
    private EnrolmentGuide? _enrolment;
    private FaceMatcher? _matcher;
    private FaceGallery? _gallery;
    private int _verifyFrames;
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        for (var i = 0; i < 5; i++)
        {
            var dot = new Ellipse { Width = 6, Height = 6, Fill = (Brush)FindResource("Aura.Violet"), Visibility = Visibility.Collapsed };
            _landmarks.Add(dot);
            Overlay.Children.Add(dot);
        }

        var args = Environment.GetCommandLineArgs();
        var snapshot = Array.IndexOf(args, "--snapshot");
        if (snapshot >= 0 && snapshot + 1 < args.Length)
        {
            // Diagnostics: render this window (consent screen; the camera is never opened) to a PNG and exit.
            Loaded += async (_, _) =>
            {
                ConsentOverlay.Visibility = Visibility.Visible;
                await DescribeCamerasAsync();
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var root = (FrameworkElement)Content;
                var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = System.IO.File.Create(args[snapshot + 1]))
                {
                    encoder.Save(stream);
                }

                Application.Current.Shutdown();
            };
            return;
        }

        Loaded += async (_, _) => await StartAsync();
        Closing += OnClosing;
    }

    private bool HasConsent => _consent.Load()?.Agreed == true;

    private async Task StartAsync()
    {
        var decision = _consent.Load();
        ConsentOverlay.Visibility = decision is null ? Visibility.Visible : Visibility.Collapsed;
        ApplyConsent();
        await DescribeCamerasAsync();
        if (decision is null)
        {
            PreviewMessage.Text = "The camera starts after you choose an option.";
            return; // the camera is not opened until the user has decided (OnAgree / OnDecline)
        }

        await StartCameraAsync();
    }

    private async Task StartCameraAsync()
    {
        if (_session is not null)
        {
            return;
        }

        try
        {
            _session = new FaceSession { Mode = HasConsent ? SessionMode.Detect : SessionMode.PreviewOnly };
            _session.FrameProcessed += (_, frame) => Dispatcher.BeginInvoke(() => Show(frame));
            await _session.StartAsync();
            PreviewMessage.Visibility = Visibility.Collapsed;
            CameraInfo.Text += _session.Access == CameraAccess.SharedReadOnly
                ? "\nAnother app is using the camera: sharing it read-only."
                : "\nCamera opened.";
        }
        catch (UnauthorizedAccessException)
        {
            PreviewMessage.Text = "Camera access is off. Turn it on in Windows Settings → Privacy & security → Camera.";
        }
        catch (Exception ex)
        {
            PreviewMessage.Text = $"The camera could not start ({ex.GetType().Name}).";
        }

        LoadGallery();
    }

    private async Task DescribeCamerasAsync()
    {
        var cameras = await new CameraDiscovery().EnumerateAsync();
        CameraInfo.Text = cameras.Count == 0
            ? "No camera found."
            : string.Join("\n", cameras.Select(c =>
                $"{c.Name} — {string.Join(" + ", c.Sources.Select(s => s.Kind).Distinct())}" +
                $"{(c.VidPid is null ? string.Empty : $", USB {c.VidPid}")}{(c.IsBuiltIn ? ", built in" : string.Empty)}{(c.IsVirtual ? ", VIRTUAL (untrusted)" : string.Empty)}"));
    }

    private void ApplyConsent()
    {
        var agreed = HasConsent;
        BiometricPanel.Visibility = agreed ? Visibility.Visible : Visibility.Collapsed;
        NoConsentPanel.Visibility = agreed || ConsentOverlay.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (_session is not null)
        {
            _session.Mode = agreed ? (_enrolment is not null || _matcher is not null ? SessionMode.Embed : SessionMode.Detect) : SessionMode.PreviewOnly;
        }

        if (!agreed)
        {
            FaceBox.Visibility = Visibility.Collapsed;
            _landmarks.ForEach(l => l.Visibility = Visibility.Collapsed);
            FaceInfo.Text = string.Empty;
        }
    }

    private void Show(SessionFrame result)
    {
        var frame = result.Frame;
        if (_bitmap is null || _bitmap.PixelWidth != frame.Width || _bitmap.PixelHeight != frame.Height)
        {
            _bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null);
            Preview.Source = _bitmap;
            Overlay.Width = frame.Width;
            Overlay.Height = frame.Height;
        }

        _bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels, frame.Stride, 0);
        if (!HasConsent || result.Analysis is not { } analysis)
        {
            return;
        }

        if (analysis.Face is { } face)
        {
            Canvas.SetLeft(FaceBox, face.Face.Box.X);
            Canvas.SetTop(FaceBox, face.Face.Box.Y);
            FaceBox.Width = Math.Max(1, face.Face.Box.Width);
            FaceBox.Height = Math.Max(1, face.Face.Box.Height);
            FaceBox.Stroke = (Brush)FindResource(face.Quality.Passed ? "Aura.Cyan" : "Aura.Mist");
            FaceBox.Visibility = Visibility.Visible;
            for (var i = 0; i < 5; i++)
            {
                Canvas.SetLeft(_landmarks[i], face.Face.Landmarks[i].X - 3);
                Canvas.SetTop(_landmarks[i], face.Face.Landmarks[i].Y - 3);
                _landmarks[i].Visibility = Visibility.Visible;
            }

            var q = face.Quality;
            FaceInfo.Text = (q.Passed ? "Face OK" : string.Join(" · ", q.Problems)) +
                $"\nwidth {q.FaceWidth:0} px · yaw {q.YawDegrees:0}° · pitch {q.PitchDegrees:0}° · sharpness {q.Sharpness:0} · light {q.Brightness:0} · {result.ProcessMs:0} ms";
        }
        else
        {
            FaceBox.Visibility = Visibility.Collapsed;
            _landmarks.ForEach(l => l.Visibility = Visibility.Collapsed);
            FaceInfo.Text = analysis.Rejection ?? string.Empty;
        }

        PadInfo.Text = result.Pad is { } pad ? DescribePad(pad) : string.Empty;
        if (result.Embedding is { } embedding)
        {
            OnEmbedding(embedding);
        }
    }

    /// <summary>Phase 7 research signals, as raw values: no threshold is calibrated, so no verdict is shown.</summary>
    private string DescribePad(PadSignals pad)
    {
        var liveness = pad.Liveness is { } l
            ? $"MiniFASNet bona fide {l.BonaFide:0.00}"
            : _session?.LivenessAvailable == false ? "MiniFASNet: model not installed" : "MiniFASNet: —";
        var motion = pad.Motion is { } m ? $"motion {m.Jitter:0.000} · non-rigid {m.NonRigidity:0.000}" : "motion: collecting";
        return $"{liveness}\n{motion} · texture peak {pad.Texture.PeakShare:0.000}";
    }

    // ---------------------------------------------------------------- enrolment

    private void OnEnrol(object sender, RoutedEventArgs e)
    {
        if (_gallery is { IsEnrolled: true } &&
            MessageBox.Show(this, "Replace your stored face templates with a new enrolment?", "IrisAura Face Lab", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
        {
            return;
        }

        _matcher = null;
        _enrolment = new EnrolmentGuide();
        EnrolProgress.Value = 0;
        EnrolPrompt.Text = _enrolment.Prompt;
        EnrolButton.IsEnabled = false;
        CancelEnrolButton.IsEnabled = true;
        VerifyButton.IsEnabled = false;
        ApplyConsent();
    }

    private void OnCancelEnrol(object sender, RoutedEventArgs e) => EndEnrolment("Enrolment cancelled. Nothing was stored.");

    private void EndEnrolment(string message)
    {
        _enrolment = null;
        EnrolPrompt.Text = message;
        EnrolButton.IsEnabled = true;
        CancelEnrolButton.IsEnabled = false;
        VerifyButton.IsEnabled = _gallery is { IsEnrolled: true };
        ApplyConsent();
    }

    private void OnEmbedding(float[] embedding)
    {
        if (_enrolment is { } enrolment && !_busy)
        {
            var warning = enrolment.Add(embedding);
            EnrolProgress.Value = enrolment.Step;
            EnrolPrompt.Text = warning ?? enrolment.Prompt;
            if (enrolment.IsComplete)
            {
                _busy = true;
                try
                {
                    _vault.Save(enrolment.Gallery);
                    _gallery = enrolment.Gallery;
                    EndEnrolment("Enrolled: 5 templates stored, encrypted on this PC.");
                }
                catch (Exception ex)
                {
                    EndEnrolment($"Could not store the templates ({ex.GetType().Name}). Nothing was kept.");
                }
                finally
                {
                    _busy = false;
                }

                ShowData();
            }
        }
        else if (_matcher is { } matcher && _gallery is { } gallery)
        {
            var score = FaceMatcher.Score(gallery, embedding);
            var matched = matcher.Add(score);
            _verifyFrames++;
            VerifyResult.Text = $"Score {score:0.000} (threshold {matcher.Threshold:0.000}, experimental) · {matcher.Passing} of the last {matcher.Window} frames passed";
            if (matched || _verifyFrames >= 15)
            {
                VerifyResult.Text = (matched ? "Matched: " : "Not matched: ") +
                    $"{matcher.Passing} of the last {matcher.Window} frames at or above {matcher.Threshold:0.000}. This is a self-check, not a security result.";
                _matcher = null;
                VerifyButton.IsEnabled = true;
                ApplyConsent();
            }
        }
    }

    // ---------------------------------------------------------------- self-check

    private void OnVerify(object sender, RoutedEventArgs e)
    {
        if (_gallery is not { IsEnrolled: true })
        {
            return;
        }

        _matcher = new FaceMatcher();
        _verifyFrames = 0;
        VerifyButton.IsEnabled = false;
        VerifyResult.Text = "Look at the camera…";
        ApplyConsent();
    }

    // ---------------------------------------------------------------- data

    private void LoadGallery()
    {
        try
        {
            _gallery = HasConsent ? _vault.Load() : null;
        }
        catch (VaultException ex)
        {
            _gallery = null;
            DataInfo.Text = ex.Message;
        }

        VerifyButton.IsEnabled = _gallery is { IsEnrolled: true };
        ShowData();
    }

    private void ShowData()
    {
        DataInfo.Text = _gallery is { IsEnrolled: true } g
            ? $"{g.Anchors.Count} templates (model {g.Model}), enrolled {g.Anchors[0].CreatedAt.LocalDateTime:d}.\n" +
              (_vault.IsHardwareBacked == true ? "Protected by this device's TPM." : "Protected by a software key (no usable TPM).") +
              $"\nStored in {_vault.FilePath}"
            : "Nothing stored.";
    }

    private void OnErase(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Erase all face data? This removes your face templates, their protection key and your consent decision.",
                "IrisAura Face Lab", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        _enrolment = null;
        _matcher = null;
        var report = _vault.EraseAll();
        var consentRemoved = _consent.Delete();
        _gallery = null;
        MessageBox.Show(this,
            $"Done.\nTemplates deleted: {(report.GalleryDeleted ? "yes" : "none stored")}\nProtection key deleted: {(report.KeyDeleted ? "yes" : "none")}\n" +
            $"Leftover files removed: {report.TempFilesDeleted}\nConsent decision removed: {(consentRemoved ? "yes" : "none")}\n\nFace Lab keeps no pictures, logs or caches of your face.",
            "IrisAura Face Lab");
        ConsentOverlay.Visibility = Visibility.Visible;
        EndEnrolment("Capture five views of your face.");
        ApplyConsent();
        ShowData();
    }

    // ---------------------------------------------------------------- consent

    private async void OnAgree(object sender, RoutedEventArgs e)
    {
        _consent.Save(agreed: true);
        ConsentOverlay.Visibility = Visibility.Collapsed;
        ApplyConsent();
        LoadGallery();
        await StartCameraAsync();
    }

    private async void OnDecline(object sender, RoutedEventArgs e)
    {
        _consent.Save(agreed: false);
        ConsentOverlay.Visibility = Visibility.Collapsed;
        ApplyConsent();
        await StartCameraAsync();
    }

    private void OnReviewConsent(object sender, RoutedEventArgs e) => ConsentOverlay.Visibility = Visibility.Visible;

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_session is { } session)
        {
            _session = null;
            await session.DisposeAsync(); // releases the camera
        }
    }
}
