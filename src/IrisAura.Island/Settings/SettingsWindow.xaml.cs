using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Calls;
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
        AutoHide.IsChecked = s.AutoHideWhenIdle;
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
