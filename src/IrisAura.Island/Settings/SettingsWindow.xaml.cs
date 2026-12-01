using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Calls;
using IrisAura.Island.Providers.Notifications;
using IrisAura.Island.Providers.Sdk;
using Serilog;

namespace IrisAura.Island.Settings;

/// <summary>What the settings window reads and changes; supplied by the App so the window holds no engine state.</summary>
public sealed class SettingsContext
{
    public required Func<IslandSettings> Get { get; init; }

    /// <summary>Saves a change and applies it to the shell (options, hover, full-screen, lip).</summary>
    public required Action<Func<IslandSettings, IslandSettings>> SaveAndApply { get; init; }

    public required Func<IReadOnlyList<ProviderStatus>> Providers { get; init; }

    public required Action<string, bool> SetProviderEnabled { get; init; }

    public ISet<string> HiddenProviders { get; init; } = new HashSet<string>();

    public required Func<IReadOnlyList<SdkAppInfo>> SdkApps { get; init; }

    public required Action<string, bool> SetSdkAppBlocked { get; init; }

    public required Action<IReadOnlyList<CallApp>> SetCallApps { get; init; }

    public required string DataFolder { get; init; }

    public required string NoticesPath { get; init; }

    /// <summary>Writes a redacted support file to the given path (Phase 9); false on failure.</summary>
    public Func<string, bool>? CreateSupportFile { get; init; }

    /// <summary>Notifications (ADR 0015); <see langword="null"/> hides the section.</summary>
    public NotificationSettingsContext? Notifications { get; init; }
}

/// <summary>Where notifications stand for this user.</summary>
/// <param name="Shipped">The identity package is next to the exe.</param>
/// <param name="Registered">The identity package is registered for this user.</param>
/// <param name="HasIdentity">This Island process runs with package identity.</param>
/// <param name="Access">Windows' answer for notification access.</param>
/// <param name="Running">The notification provider is reading notifications.</param>
public sealed record NotificationStatus(bool Shipped, bool Registered, bool HasIdentity, NotificationAccess Access, bool Running)
{
    /// <summary>The sentence shown at the top of the section (pure; unit-tested).</summary>
    public string Describe() => this switch
    {
        { Running: true } => "On: notifications from your apps drop from the Island and are listed in the notification panel.",
        { Shipped: false, Registered: false } => "Not available in this build: the notification package is missing.",
        { Registered: false } => "Off. Turning them on registers a small IrisAura package for your account (no admin rights) and restarts the Island once.",
        { HasIdentity: false } => "Almost there: restart the Island. If IrisAura was moved or reinstalled in another folder, choose \"Turn on notifications\" again.",
        { Access: NotificationAccess.Denied } => "Windows does not allow the Island to read notifications. Choose \"Allow access…\" or allow it in Windows Settings → Privacy & security → Notifications.",
        { Access: NotificationAccess.Unspecified } => "One more step: choose \"Allow access…\" and confirm in the Windows prompt.",
        { Access: NotificationAccess.Unsupported } => "This version of Windows does not let apps read notifications.",
        _ => "Notifications are switched off on the Island.",
    };
}

/// <summary>Notification actions the settings window can take (supplied by the App).</summary>
public sealed class NotificationSettingsContext
{
    public required Func<NotificationStatus> Status { get; init; }

    /// <summary>Registers the identity package and restarts the Island on success.</summary>
    public required Func<Task<IdentityResult>> TurnOnAsync { get; init; }

    /// <summary>Asks Windows for access (its consent prompt) and starts the provider when allowed.</summary>
    public required Func<Task<NotificationAccess>> RequestAccessAsync { get; init; }

    /// <summary>Removes the identity package and restarts the Island.</summary>
    public required Func<Task<IdentityResult>> TurnOffAsync { get; init; }

    /// <summary>Whether the provider is switched on in settings.</summary>
    public required Func<bool> IsShown { get; init; }

    public required Action<bool> SetShown { get; init; }

    /// <summary>Apps seen in notifications this session plus the blocked ones.</summary>
    public required Func<IReadOnlyList<NotificationAppSetting>> Apps { get; init; }

    public required Action OpenDrawer { get; init; }
}

/// <summary>
/// The Island's own settings window (BLUEPRINT §8.7), opened from the menu, the tray icon or
/// <c>IrisAura.Island.exe --settings</c>. Every change applies at once and is saved; there is no OK button.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsContext _context;
    private bool _loading = true; // InitializeComponent raises change events (slider minimum, radio defaults): never save those

    public SettingsWindow(SettingsContext context)
    {
        _context = context;
        InitializeComponent();
        Load();
        Activated += (_, _) => RefreshLists(); // provider states and SDK apps change while the window is open
    }

    private void Load()
    {
        _loading = true;
        var s = _context.Get();
        (s.Monitor == "FollowCursor" ? MonitorCursor : MonitorPrimary).IsChecked = true;
        Glass.IsChecked = s.GlassAppearance;
        SideIslandBox.IsChecked = s.SideIsland;
        EdgeBox.IsChecked = s.NotificationEdge;
        PanelCalendarBox.IsChecked = s.PanelCalendar;
        PanelMirrorBox.IsChecked = s.PanelCameraMirror;
        AutoHide.IsChecked = s.AutoHideWhenIdle;
        NotifyHide.IsChecked = s.NotificationsHideContent;
        NotifyDuringQuiet.IsChecked = s.NotificationsDuringWindowsQuiet;
        OverFullscreen.IsChecked = s.ShowOverFullscreen;
        HideInFront.IsChecked = s.HideWhenSourceAppInFront;
        HoverDelay.Value = s.HoverDelayMs;
        HoverLabel.Text = $"Open the panel after hovering for {s.HoverDelayMs} ms";
        (s.ReducedMotion switch { "On" => MotionReduced, "Off" => MotionFull, _ => MotionWindows }).IsChecked = true;
        CallApps.Text = CallAppList.Format(CallAppList.ToCallApps(s.CallApps));
        AboutText.Text = $"IrisAura Island {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)}. Settings file: {Path.Combine(_context.DataFolder, "island-settings.json")}";
        NoticesButton.IsEnabled = File.Exists(_context.NoticesPath);
        _loading = false;
        RefreshLists();
    }

    private void RefreshLists()
    {
        RefreshNotifications();
        ProviderList.Children.Clear();
        foreach (var p in _context.Providers().Where(p => !_context.HiddenProviders.Contains(p.Id)))
        {
            var note = p.State switch
            {
                ProviderState.Unavailable when p.IsEnabled => " — not available on this device",
                ProviderState.Faulted when p.IsEnabled => " — stopped after an error (tick again to restart)",
                _ => string.Empty,
            };
            var box = new CheckBox { Content = p.DisplayName + note, IsChecked = p.IsEnabled, Tag = p };
            box.Click += (_, _) =>
            {
                var retry = p.IsEnabled && p.State is ProviderState.Faulted or ProviderState.Unavailable;
                _context.SetProviderEnabled(p.Id, retry || box.IsChecked == true);
                Dispatcher.BeginInvoke(RefreshLists, System.Windows.Threading.DispatcherPriority.Background);
            };
            ProviderList.Children.Add(box);
        }

        SdkList.Children.Clear();
        var apps = _context.SdkApps();
        if (apps.Count == 0)
        {
            SdkList.Children.Add(new TextBlock { Text = "No app has used the SDK yet.", Style = (Style)FindResource("Note") });
        }

        foreach (var app in apps)
        {
            var label = app.Display + (app.Connected ? " · connected" : string.Empty) + (app.Activities > 0 ? $" · {app.Activities} shown" : string.Empty);
            var box = new CheckBox { Content = label, IsChecked = !app.Blocked };
            box.Click += (_, _) => _context.SetSdkAppBlocked(app.Key, box.IsChecked != true);
            SdkList.Children.Add(box);
        }
    }

    private void OnShellChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var monitor = MonitorCursor.IsChecked == true ? "FollowCursor" : "Primary";
        var motion = MotionReduced.IsChecked == true ? "On" : MotionFull.IsChecked == true ? "Off" : "FollowWindows";
        _context.SaveAndApply(s => s with
        {
            Monitor = monitor,
            GlassAppearance = Glass.IsChecked == true,
            SideIsland = SideIslandBox.IsChecked == true,
            NotificationEdge = EdgeBox.IsChecked == true,
            PanelCalendar = PanelCalendarBox.IsChecked == true,
            PanelCameraMirror = PanelMirrorBox.IsChecked == true,
            AutoHideWhenIdle = AutoHide.IsChecked == true,
            ShowOverFullscreen = OverFullscreen.IsChecked == true,
            HideWhenSourceAppInFront = HideInFront.IsChecked == true,
            ReducedMotion = motion,
        });
    }

    private void OnHoverDelayChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || HoverLabel is null)
        {
            return;
        }

        var ms = (int)Math.Round(e.NewValue);
        HoverLabel.Text = $"Open the panel after hovering for {ms} ms";
        _context.SaveAndApply(s => s with { HoverDelayMs = ms });
    }

    private void OnSaveCallApps(object sender, RoutedEventArgs e)
    {
        var apps = CallAppList.Parse(CallApps.Text, out var errors);
        if (apps.Count == 0)
        {
            CallAppsStatus.Text = "No valid lines: nothing saved." + (errors.Count > 0 ? " " + string.Join("; ", errors) : string.Empty);
            return;
        }

        _context.SaveAndApply(s => s with { CallApps = apps });
        _context.SetCallApps(CallAppList.ToCallApps(apps));
        CallApps.Text = CallAppList.Format(CallAppList.ToCallApps(apps));
        CallAppsStatus.Text = $"Saved {apps.Count} apps." + (errors.Count > 0 ? " Ignored: " + string.Join("; ", errors) : string.Empty);
    }

    private void OnResetCallApps(object sender, RoutedEventArgs e)
    {
        _context.SaveAndApply(s => s with { CallApps = null });
        _context.SetCallApps(CallApp.Defaults);
        CallApps.Text = CallAppList.Format(CallApp.Defaults);
        CallAppsStatus.Text = "Built-in list restored.";
    }

    private void OnOpenData(object sender, RoutedEventArgs e) => Open(_context.DataFolder);

    // ---------------------------------------------------------------- notifications (ADR 0015)

    private void RefreshNotifications()
    {
        if (_context.Notifications is not { } n)
        {
            NotificationsSection.Visibility = Visibility.Collapsed;
            return;
        }

        var status = n.Status();
        NotifyStatus.Text = status.Describe();
        NotifyTurnOn.Visibility = !status.HasIdentity && status.Shipped ? Visibility.Visible : Visibility.Collapsed;
        NotifyAllow.Visibility = status.HasIdentity && status.Access is NotificationAccess.Unspecified or NotificationAccess.Denied
            ? Visibility.Visible : Visibility.Collapsed;
        NotifyTurnOff.Visibility = status.Registered ? Visibility.Visible : Visibility.Collapsed;
        NotifyDrawer.IsEnabled = status.Running;
        var wasLoading = _loading;
        _loading = true;
        NotifyShow.IsChecked = n.IsShown();
        _loading = wasLoading;

        NotifyApps.Children.Clear();
        var blocked = _context.Get().NotificationsBlockedApps;
        var apps = n.Apps();
        if (apps.Count == 0)
        {
            NotifyApps.Children.Add(new TextBlock { Text = "Apps appear here after their first notification.", Style = (Style)FindResource("Note") });
        }

        foreach (var app in apps)
        {
            var isBlocked = blocked.Any(b => string.Equals(b.Id, app.Id, StringComparison.OrdinalIgnoreCase));
            var box = new CheckBox { Content = app.Name, IsChecked = !isBlocked };
            box.Click += (_, _) => _context.SaveAndApply(s =>
            {
                var list = s.NotificationsBlockedApps.Where(b => !string.Equals(b.Id, app.Id, StringComparison.OrdinalIgnoreCase)).ToList();
                if (box.IsChecked != true)
                {
                    list.Add(app);
                }

                return s with { NotificationsBlockedApps = list };
            });
            NotifyApps.Children.Add(box);
        }
    }

    private async void OnNotifyTurnOn(object sender, RoutedEventArgs e)
    {
        if (_context.Notifications is not { } n)
        {
            return;
        }

        NotifyTurnOn.IsEnabled = false;
        NotifyStatus.Text = "Turning notifications on…";
        var result = await n.TurnOnAsync();
        NotifyStatus.Text = result.Message;
        NotifyTurnOn.IsEnabled = true;
    }

    private async void OnNotifyAllow(object sender, RoutedEventArgs e)
    {
        if (_context.Notifications is not { } n)
        {
            return;
        }

        var access = await n.RequestAccessAsync();
        RefreshNotifications();
        if (access != NotificationAccess.Allowed)
        {
            NotifyStatus.Text = "Windows did not allow access. You can allow it in Windows Settings → Privacy & security → Notifications, then come back here.";
        }
    }

    private async void OnNotifyTurnOff(object sender, RoutedEventArgs e)
    {
        if (_context.Notifications is not { } n)
        {
            return;
        }

        NotifyTurnOff.IsEnabled = false;
        var result = await n.TurnOffAsync();
        NotifyStatus.Text = result.Message;
        NotifyTurnOff.IsEnabled = true;
    }

    private void OnNotifyDrawer(object sender, RoutedEventArgs e) => _context.Notifications?.OpenDrawer();

    private void OnNotifyShow(object sender, RoutedEventArgs e)
    {
        if (_loading || _context.Notifications is not { } n)
        {
            return;
        }

        n.SetShown(NotifyShow.IsChecked == true);
        Dispatcher.BeginInvoke(RefreshNotifications, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OnNotifyChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        _context.SaveAndApply(s => s with
        {
            NotificationsHideContent = NotifyHide.IsChecked == true,
            NotificationsDuringWindowsQuiet = NotifyDuringQuiet.IsChecked == true,
        });
    }

    private void OnWindowsNotificationSettings(object sender, RoutedEventArgs e) => OpenUri("ms-settings:notifications");

    private static void OpenUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Information("Settings could not open a Windows settings page: {Error}", ex.GetType().Name);
        }
    }

    private void OnSupportFile(object sender, RoutedEventArgs e)
    {
        if (_context.CreateSupportFile is null)
        {
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save an IrisAura Island support file",
            FileName = $"IrisAura-Island-support-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            Filter = "Zip file|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        SupportStatus.Text = _context.CreateSupportFile(dialog.FileName)
            ? "Saved. Open it to check what it contains before you send it to anyone; IrisAura sends nothing itself."
            : "The support file could not be written.";
    }

    private void OnNotices(object sender, RoutedEventArgs e) => Open(_context.NoticesPath);

    private void OnResetSettings(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Reset all Island settings to their defaults? Activities you switched off are switched on again and blocked SDK apps are unblocked.",
                "IrisAura Island", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        var defaults = new IslandSettings();

        foreach (var p in _context.Providers().Where(p => !_context.HiddenProviders.Contains(p.Id)))
        {
            _context.SetProviderEnabled(p.Id, p.Id != CallProvider.ProviderId); // call detection is off by default (beta)
        }

        foreach (var app in _context.SdkApps().Where(a => a.Blocked))
        {
            _context.SetSdkAppBlocked(app.Key, false);
        }

        _context.SetCallApps(CallApp.Defaults);
        _context.SaveAndApply(current => defaults with { CameraMirror = current.CameraMirror }); // the mirror has its own switch in the panel
        Load();
    }

    private static void Open(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.HasExtension(path) ? Path.GetDirectoryName(path)! : path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Information("Settings could not open a location: {Error}", ex.GetType().Name);
        }
    }
}
