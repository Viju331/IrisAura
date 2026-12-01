using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using IrisAura.Island.Diagnostics;
using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Audio;
using IrisAura.Island.Providers.Calls;
using IrisAura.Island.Providers.Devices;
using IrisAura.Island.Providers.Downloads;
using IrisAura.Island.Providers.Hud;
using IrisAura.Island.Providers.Media;
using IrisAura.Island.Providers.Notifications;
using IrisAura.Island.Providers.Power;
using IrisAura.Island.Providers.Privacy;
using IrisAura.Island.Providers.Sdk;
using IrisAura.Island.Providers.Timers;
using IrisAura.Island.Shell;
using IrisAura.Island.Views;
using IrisAura.Island.Views.Panel;
using Serilog;

namespace IrisAura.Island;

/// <summary>
/// IrisAura Island entry point. One instance per user session.
/// <list type="bullet">
/// <item><c>--debug</c>: show the debug panel (always shown in Debug builds).</item>
/// <item><c>--quit</c>: ask the running instance to exit.</item>
/// <item><c>--settings</c>: open the settings window (in the running instance, if there is one).</item>
/// <item><c>--notifications</c>: open the notification drawer (ADR 0015).</item>
/// <item><c>--unregister-identity</c>: remove the notification identity package for this user, then exit.</item>
/// <item><c>--uninstall-cleanup</c>: remove this user's Island data and identity package, then exit (MSI uninstall, ADR 0016).</item>
/// <item><c>--selftest &lt;report.json&gt;</c> / <c>--perf &lt;report.json&gt;</c>: integration self-test, then exit (0 = all passed).</item>
/// </list>
/// A second launch shows a hidden Island again (and its debug panel when started with <c>--debug</c>).
/// </summary>
public partial class App : Application
{
    private const string InstanceMutexName = @"Local\IrisAura.Island.Instance";
    private const string QuitEventName = @"Local\IrisAura.Island.Quit";
    private const string ShowEventName = @"Local\IrisAura.Island.Show";
    private const string ShowDebugEventName = @"Local\IrisAura.Island.ShowDebug";
    private const string ShowSettingsEventName = @"Local\IrisAura.Island.ShowSettings";
    private const string ShowDrawerEventName = @"Local\IrisAura.Island.ShowNotifications";

    private readonly List<RegisteredWaitHandle> _waits = [];
    private readonly List<EventWaitHandle> _events = [];
    private Mutex? _instanceMutex;
    private IslandWindow? _island;
    private IslandOptions? _options;
    private ActivityManager? _manager;
    private ActivityProviderHost? _host;
    private IslandController? _controller;
    private DebugActivityProvider? _debugProvider;
    private DebugPanelWindow? _debugPanel;
    private Settings.SettingsWindow? _settingsWindow;
    private CallProvider? _calls;
    private CoreAudioLevelMeter? _levels;
    private CapabilityUsageMonitor? _capabilities;
    private TimerProvider? _timers;
    private NotificationProvider? _notifications;
    private NotificationDrawer? _drawer;
    private NotificationDrawerViewModel? _drawerModel;
    private EdgeHandle? _edgeHandle;
    private readonly Providers.Controls.IQuickControls _quickControls = new Providers.Controls.WindowsQuickControls();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // DLL planting hardening (THREAT_MODEL T-13): later LoadLibrary calls search only the application folder and
        // System32, never the current directory or PATH.
        Interop.NativeMethods.SetDefaultDllDirectories(Interop.NativeMethods.LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        var args = e.Args;
        var quit = args.Contains("--quit", StringComparer.OrdinalIgnoreCase);
        var debug = args.Contains("--debug", StringComparer.OrdinalIgnoreCase);
        var openSettings = args.Contains("--settings", StringComparer.OrdinalIgnoreCase);
        var openDrawer = args.Contains("--notifications", StringComparer.OrdinalIgnoreCase);
        var requestNotificationAccess = args.Contains("--allow-notifications", StringComparer.OrdinalIgnoreCase);
        var perfOnly = args.Contains("--perf", StringComparer.OrdinalIgnoreCase);
        var selfTestIndex = Array.FindIndex(args, a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--perf", StringComparison.OrdinalIgnoreCase));
        var selfTestPath = selfTestIndex >= 0
            ? (selfTestIndex + 1 < args.Length ? args[selfTestIndex + 1] : "island-selftest.json")
            : null;

        var probeIndex = Array.FindIndex(args, a => a.Equals("--media-probe", StringComparison.OrdinalIgnoreCase));
        if (probeIndex >= 0)
        {
            // Diagnostic only: no window, no single-instance lock, no persisted state.
            var probePath = probeIndex + 1 < args.Length ? args[probeIndex + 1] : "media-probe.json";
            var artIndex = Array.FindIndex(args, a => a.Equals("--save-artwork", StringComparison.OrdinalIgnoreCase));
            var artDir = artIndex >= 0 && artIndex + 1 < args.Length ? args[artIndex + 1] : null;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                var code = 1;
                try
                {
                    code = await MediaProbe.RunAsync(probePath, artDir);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(probePath, $"{{ \"error\": \"{ex.GetType().Name}\" }}");
                }

                Shutdown(code);
            }));
            return;
        }

        if (args.Contains("--uninstall-cleanup", StringComparer.OrdinalIgnoreCase))
        {
            // Full uninstall (MSI custom action, as the uninstalling user; ADR 0016): delete this user's Island files,
            // then the notification identity package. No logging here, so no new log file is created. --data-root DIR
            // (tests) cleans another folder and leaves the running Island and the package alone.
            var rootIndex = Array.FindIndex(args, a => a.Equals("--data-root", StringComparison.OrdinalIgnoreCase));
            var customRoot = rootIndex >= 0 && rootIndex + 1 < args.Length ? args[rootIndex + 1] : null;
            if (customRoot is null)
            {
                StopRunningIsland();
            }

            var removal = IslandUserData.Remove(customRoot ?? IslandUserData.DefaultRoot);
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                if (customRoot is null)
                {
                    await IdentityPackage.UnregisterAsync(); // last: Windows closes this process if it has identity
                }

                Shutdown(removal.Failed == 0 ? 0 : 1);
            }));
            return;
        }

        if (args.Contains("--unregister-identity", StringComparer.OrdinalIgnoreCase))
        {
            // Uninstall (MSI custom action, as the installing user) or support: remove this user's identity package.
            ConfigureLogging();
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                var result = await IdentityPackage.UnregisterAsync();
                Log.CloseAndFlush();
                Shutdown(result.Succeeded ? 0 : 1);
            }));
            return;
        }

        if (args.Contains("--register-identity", StringComparer.OrdinalIgnoreCase))
        {
            // Support / test devices: register this user's identity package without the settings window.
            ConfigureLogging();
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                var result = await IdentityPackage.RegisterAsync();
                Console.Out.WriteLine(result.Message);
                Log.CloseAndFlush();
                Shutdown(result.Succeeded ? 0 : 1);
            }));
            return;
        }

        var notificationProbeIndex = Array.FindIndex(args, a => a.Equals("--notification-probe", StringComparison.OrdinalIgnoreCase));
        if (notificationProbeIndex >= 0)
        {
            // Diagnostic only (ADR 0015 evidence): identity, registration, access and the NUMBER of notifications.
            // Never any notification content, app name or id.
            var probePath = notificationProbeIndex + 1 < args.Length ? args[notificationProbeIndex + 1] : "notification-probe.json";
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                var watchIndex = Array.FindIndex(args, a => a.Equals("--watch", StringComparison.OrdinalIgnoreCase));
                var watch = watchIndex >= 0 && watchIndex + 1 < args.Length && int.TryParse(args[watchIndex + 1], out var w) ? w : 0;
                Shutdown(await NotificationProbe.RunAsync(probePath, args.Contains("--request-access", StringComparer.OrdinalIgnoreCase), watch));
            }));
            return;
        }

        var restartIndex = Array.FindIndex(args, a => a.Equals("--restart-after", StringComparison.OrdinalIgnoreCase));
        if (restartIndex >= 0 && restartIndex + 1 < args.Length && int.TryParse(args[restartIndex + 1], out var previousPid))
        {
            // Restart after turning notifications on or off: package identity applies to new processes only, and the
            // previous Island must release the single-instance lock first.
            try
            {
                using var previous = Process.GetProcessById(previousPid);
                previous.WaitForExit(15_000);
            }
            catch (ArgumentException)
            {
                // already gone
            }
        }

        var bundleIndex = Array.FindIndex(args, a => a.Equals("--support-bundle", StringComparison.OrdinalIgnoreCase));
        if (bundleIndex >= 0 && bundleIndex + 1 < args.Length)
        {
            // Privacy-safe support file (Phase 9): redacted logs, crash reports, settings and system facts; nothing is sent.
            Shutdown(CreateSupportBundle(args[bundleIndex + 1]) ? 0 : 1);
            return;
        }

        var settingsShotIndex = Array.FindIndex(args, a => a.Equals("--settings-snapshot", StringComparison.OrdinalIgnoreCase));
        if (settingsShotIndex >= 0 && settingsShotIndex + 1 < args.Length)
        {
            // Diagnostic only: renders the settings window with sample data to a PNG; reads and writes no settings.
            Settings.SettingsSnapshot.Render(args[settingsShotIndex + 1]);
            Shutdown(0);
            return;
        }

        var notificationShotIndex = Array.FindIndex(args, a => a.Equals("--notifications-snapshot", StringComparison.OrdinalIgnoreCase));
        if (notificationShotIndex >= 0 && notificationShotIndex + 1 < args.Length)
        {
            // Diagnostic only: banner and drawer with sample notifications to a PNG; reads no real notifications.
            NotificationSnapshot.Render(args[notificationShotIndex + 1]);
            Shutdown(0);
            return;
        }

        var verifyIndex = Array.FindIndex(args, a => a.Equals("--verify-update", StringComparison.OrdinalIgnoreCase));
        if (verifyIndex >= 0)
        {
            // Offline update verification (BLUEPRINT §12.5): --verify-update MANIFEST MSI [--trust-thumbprint SHA1]...
            Shutdown(VerifyUpdate(args, verifyIndex));
            return;
        }

        var privacyProbeIndex = Array.FindIndex(args, a => a.Equals("--privacy-probe", StringComparison.OrdinalIgnoreCase));
        if (privacyProbeIndex >= 0)
        {
            // Diagnostic only (KI-088): camera / microphone usage monitor, counts only; no window, no single-instance lock.
            var probePath = privacyProbeIndex + 1 < args.Length ? args[privacyProbeIndex + 1] : "privacy-probe.json";
            var secondsIndex = Array.FindIndex(args, a => a.Equals("--seconds", StringComparison.OrdinalIgnoreCase));
            var seconds = secondsIndex >= 0 && secondsIndex + 1 < args.Length && int.TryParse(args[secondsIndex + 1], out var s) ? Math.Clamp(s, 1, 300) : 20;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                var code = 1;
                try
                {
                    code = await PrivacyProbe.RunAsync(probePath, seconds, args.Contains("--open-mic", StringComparer.OrdinalIgnoreCase));
                }
                catch (Exception ex)
                {
                    File.WriteAllText(probePath, $"{{ \"error\": \"{ex.GetType().Name}\" }}");
                }

                Shutdown(code);
            }));
            return;
        }

        var systemProbeIndex = Array.FindIndex(args, a => a.Equals("--system-probe", StringComparison.OrdinalIgnoreCase));
        if (systemProbeIndex >= 0)
        {
            // Diagnostic only (Phase 4 evidence): no window, no single-instance lock, no persisted state.
            var probePath = systemProbeIndex + 1 < args.Length ? args[systemProbeIndex + 1] : "system-probe.json";
            bool Has(string flag) => args.Contains(flag, StringComparer.OrdinalIgnoreCase);
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                var code = 1;
                try
                {
                    code = await SystemProbe.RunAsync(probePath, Has("--nudge-volume"), Has("--nudge-brightness"), Has("--probe-mic"));
                }
                catch (Exception ex)
                {
                    File.WriteAllText(probePath, $"{{ \"error\": \"{ex.GetType().Name}\" }}");
                }

                Shutdown(code);
            }));
            return;
        }

        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            // Another instance owns the session: forward the request and exit.
            Signal(quit ? QuitEventName : debug ? ShowDebugEventName : openSettings ? ShowSettingsEventName
                : openDrawer ? ShowDrawerEventName : ShowEventName);
            if (selfTestPath is not null)
            {
                File.WriteAllText(selfTestPath, "{ \"error\": \"IrisAura Island is already running; run 'IrisAura.Island.exe --quit' first.\" }");
            }

            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown(selfTestPath is null ? 0 : 2);
            return;
        }

        if (quit)
        {
            Shutdown(0);
            return;
        }

#if DEBUG
        debug = true;
#endif
        if (selfTestPath is null)
        {
            // Restart Manager closes the Island during an upgrade (installer) and starts it again afterwards. Since Phase 9
            // Windows Error Reporting also restarts it after a crash or hang (only once it has run for 60 s, so a crash at
            // start cannot loop) — the "restart on failure" of BLUEPRINT §12.1 without a scheduled task (ADR 0014).
            Interop.NativeMethods.RegisterApplicationRestart(null, Interop.NativeMethods.RESTART_NO_REBOOT);
        }

        ConfigureLogging();
        var crashes = new CrashReporter(CrashReporter.DefaultFolder, Redactor.ForCurrentUser);
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("Unhandled UI exception: {Type}", ex.Exception.GetType().Name);
            crashes.Write(ex.Exception, "UI thread", DateTimeOffset.Now);
            Log.CloseAndFlush();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            if (ex.ExceptionObject is Exception exception)
            {
                Log.Fatal("Unhandled exception on a background thread: {Type}", exception.GetType().Name);
                crashes.Write(exception, "background thread", DateTimeOffset.Now);
            }

            Log.CloseAndFlush();
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Warning("Unobserved task exception: {Type}", ex.Exception.InnerException?.GetType().Name ?? ex.Exception.GetType().Name);
            ex.SetObserved(); // a forgotten task must not take the Island down
        };

        // The self-test must not change the user's real persisted state, settings or timer.
        string StatePath(string defaultPath, string name) => selfTestPath is null
            ? defaultPath
            : Path.Combine(Path.GetTempPath(), $"irisaura-selftest-{name}-{Environment.ProcessId}.json");
        var settingsStore = new IslandSettingsStore(StatePath(IslandSettingsStore.DefaultPath, "settings"));
        var settings = settingsStore.Load();

        _options = new IslandOptions();
        if (selfTestPath is null)
        {
            _options.Apply(settings); // the self-test keeps the blueprint defaults it measures against
        }

        _island = new IslandWindow(_options);
        _manager = new ActivityManager(TimeProvider.System);
        _host = new ActivityProviderHost(_manager, SynchronizationContext.Current);
        _levels = new CoreAudioLevelMeter();
        var visuals = new AppVisualsResolver();

        var statePath = StatePath(IslandStateStore.DefaultPath, "state");

        // Providers (BLUEPRINT §8.6). Each can be switched off in the Activities menu (island-settings.json).
        _debugProvider = new DebugActivityProvider();
        _capabilities = new CapabilityUsageMonitor();
        _timers = new TimerProvider(new TimerStore(StatePath(TimerStore.DefaultPath, "timer")));
        void Add(IActivityProvider provider, bool enabledByDefault = true) =>
            _host.Register(provider, settings.IsEnabled(provider.Id, enabledByDefault));
        Add(_debugProvider);
        Add(new MediaProvider(() => new GsmtcMediaSessionSource()));
        Add(new VolumeProvider());
        Add(new BrightnessProvider());
        Add(new PowerProvider());
        Add(new BluetoothProvider());
        Add(new WiredAudioProvider());
        Add(new Providers.Network.NetworkProvider());
        Add(new PrivacyProvider(_capabilities));
        Add(_timers);
        Add(new DownloadsProvider());
        _calls = new CallProvider(_capabilities, new AudioSessionActivity(), apps: Settings.CallAppList.ToCallApps(settings.CallApps));
        Add(_calls, enabledByDefault: false); // beta (§8.6.8)

        // Notifications (§8.6.9, ADR 0015): reports itself unavailable until the user turns them on in Settings. The
        // self-test never reads the user's real notifications.
        _notifications = new NotificationProvider(
            selfTestPath is null ? () => new UserNotificationSource() : () => new UnavailableNotificationSource(),
            PrefsFrom(settings));
        Add(_notifications);

        // Activity SDK (§8.6.14): the per-user pipe. The self-test uses its own pipe name so it never collides with
        // (or is mistaken for) a running Island.
        var sdk = new SdkActivityProvider(
            settings.SdkBlockedApps,
            selfTestPath is null ? null : () => $"IrisAura.Island.SelfTest.{Environment.ProcessId}");
        Add(sdk);
        var levels = _levels;
        _controller = new IslandController(
            _island,
            _manager,
            _host,
            new IslandStateStore(statePath),
            activity => activity.View switch
            {
                MediaActivityState => new MediaActivityView(activity, levels, visuals, (id, action) => _controller?.InvokeAction(id, action), id => _controller?.OpenApp(id)),
                TimerState => new TimerActivityView(activity, (id, action) => _controller?.InvokeAction(id, action)),
                BluetoothDeviceInfo => new DeviceActivityView(activity),
                NotificationVisual => new NotificationActivityView(activity),
                _ => null,
            },
            settingsStore)
        {
            DebugMenuEnabled = debug,
            TimerProviderId = TimerProvider.ProviderId,
            HideWhenSourceAppInFront = selfTestPath is not null || settings.HideWhenSourceAppInFront,
            NotificationsDuringWindowsQuiet = settings.NotificationsDuringWindowsQuiet,
            SideIsland = _options.SideIsland,
        };
        _controller.HiddenProviders.Add(DebugActivityProvider.ProviderId);
        _controller.HiddenProviders.Add(NotificationProvider.ProviderId); // switched in Settings → Notifications
        _controller.SdkApps = () => sdk.Apps;
        _controller.SetSdkAppBlocked = (key, blocked) =>
        {
            sdk.SetBlocked(key, blocked);
            _controller.SaveSettings(s => s with { SdkBlockedApps = [.. sdk.BlockedApps] });
        };

        // Dashboard panel (Phase 4B): file tray persisted next to the other state; camera mirror off unless switched on.
        // Calendar and camera mirror cards: off unless switched on in Settings (owner request 2026-12-01); the self-test
        // keeps both, as in the blueprint layout it measures.
        var showMirror = selfTestPath is not null || settings.PanelCameraMirror;
        _controller.Dashboard = new DashboardView(
            new FileShelfView(new FileShelfStore(StatePath(FileShelfStore.DefaultPath, "shelf"))),
            new CameraMirrorView(enabled: settings.CameraMirror && showMirror && selfTestPath is null))
        {
            ShowCalendar = selfTestPath is not null || settings.PanelCalendar,
            ShowMirror = showMirror,
        };
        _controller.QuitRequested += (_, _) => Shutdown(0);
        _controller.DebugPanelRequested += (_, _) => ShowDebugPanel();
        _controller.SettingsRequested += (_, _) => ShowSettings();
        _controller.NotificationsRequested += (_, _) => ToggleDrawer();
        _island.DrawerHotkeyPressed += (_, _) => ToggleDrawer();
        _island.RightEdgeRested += (_, edge) =>
        {
            if (_drawer is not null)
            {
                return;
            }

            if (_edgeHandle is null)
            {
                _edgeHandle = new EdgeHandle();
                _island.RegisterOwnedWindow(_edgeHandle);
                _edgeHandle.OpenRequested += (_, clicked) => ToggleDrawer(forceOpen: true, fromEdge: !clicked);
            }

            _edgeHandle.ShowAt(edge.Monitor, edge.Y);
        };
        var timers = _timers;
        _controller.StartTimerRequested += (_, duration) => timers.StartTimer(duration);
        _island.TimerHotkeyPressed += (_, _) => timers.StartOrToggle();
        timers.Finished += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            System.Media.SystemSounds.Asterisk.Play(); // §8.6.10: banner, sound and shake
            _island.Shake();
        }));

        var processStart = Process.GetCurrentProcess().StartTime;
        _island.ContentRendered += (_, _) =>
        {
            var startupMs = (DateTime.Now - processStart).TotalMilliseconds;
            Log.Information("IrisAura Island first frame {StartupMs:0} ms after process start", startupMs);

            // After first paint: tray icon and providers (keeps time-to-first-frame short).
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _controller.ShowTrayIcon();
                _host.StartAll();
            }));

            if (selfTestPath is not null)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
                {
                    var snapshotIndex = Array.FindIndex(args, a => a.Equals("--snapshots", StringComparison.OrdinalIgnoreCase));
                    var test = new SelfTest(_island, _controller, _debugProvider, _host, _options, selfTestPath, startupMs)
                    {
                        SnapshotDirectory = snapshotIndex >= 0 && snapshotIndex + 1 < args.Length ? args[snapshotIndex + 1] : null,
                        TestCamera = args.Contains("--test-camera", StringComparer.OrdinalIgnoreCase),
                    };
                    var exitCode = perfOnly ? await test.RunPerfAsync() : await test.RunAsync();
                    Shutdown(exitCode);
                }));
            }
        };

        _island.Show();
        _controller.Start();

        Listen(QuitEventName, () => Shutdown(0));
        Listen(ShowEventName, () => _controller.ShowAgain());
        Listen(ShowDebugEventName, () =>
        {
            _controller.ShowAgain();
            ShowDebugPanel();
        });

        Listen(ShowSettingsEventName, () =>
        {
            _controller.ShowAgain();
            ShowSettings();
        });

        Listen(ShowDrawerEventName, () => ToggleDrawer(forceOpen: true));

        if (debug && selfTestPath is null)
        {
            ShowDebugPanel();
        }

        if (openSettings && selfTestPath is null)
        {
            ShowSettings();
        }

        if (requestNotificationAccess && selfTestPath is null && IdentityPackage.HasIdentity)
        {
            // Just turned on in Settings and restarted with identity: ask Windows now (its own consent prompt).
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () => await RequestNotificationAccessAsync()));
        }

        if (openDrawer && selfTestPath is null)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => ToggleDrawer(forceOpen: true)));
        }
    }

    private static NotificationPrefs PrefsFrom(IslandSettings settings) => new(
        settings.NotificationsHideContent,
        settings.NotificationsBlockedApps.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>Asks Windows for notification access and (re)starts the provider when it is allowed.</summary>
    private async Task<NotificationAccess> RequestNotificationAccessAsync()
    {
        var access = await UserNotificationSource.RequestAccessAsync();
        Log.Information("Notification access: {Access}", access);
        if (access == NotificationAccess.Allowed && _controller is not null && _host is not null)
        {
            _controller.SetProviderEnabled(NotificationProvider.ProviderId, true); // retries an unavailable provider
        }

        return access;
    }

    /// <summary>Starts a new Island that waits for this one to exit, then exits (package identity needs a new process).</summary>
    private void Restart(params string[] extraArgs)
    {
        if (StartReplacement(extraArgs))
        {
            Shutdown(0);
        }
    }

    /// <summary>Starts an Island that waits until this process has exited; false if it could not be started.</summary>
    private static bool StartReplacement(params string[] extraArgs)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            start.ArgumentList.Add("--restart-after");
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var arg in extraArgs)
            {
                start.ArgumentList.Add(arg);
            }

            Process.Start(start)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warning("Restart failed ({Error})", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Opens the notification drawer at the right edge of the Island's display, or closes it.</summary>
    private void ToggleDrawer(bool forceOpen = false, bool fromEdge = false)
    {
        if (_island is null || _notifications is null || _options is null)
        {
            return;
        }

        if (_drawer is not null)
        {
            if (!forceOpen)
            {
                _drawer.Close();
            }
            else
            {
                _drawer.Activate();
            }

            return;
        }

        var notifications = _notifications;
        var controls = new QuickControlsViewModel(_quickControls);
        _drawerModel = new NotificationDrawerViewModel(
            item =>
            {
                _drawer?.Close();
                if (!AppActivator.TryActivate(item.AppId))
                {
                    Log.Information("Notification app could not be brought to the front");
                }
            },
            notifications.Remove,
            ids =>
            {
                foreach (var id in ids)
                {
                    notifications.Remove(id);
                }
            })
        {
            Controls = controls,
        };
        RefreshDrawer();

        // Quick controls follow Windows while the panel is open (radios, volume keys, brightness keys).
        _ = controls.RefreshAsync();
        var controlsTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        controlsTimer.Tick += async (_, _) => await controls.RefreshAsync();
        controlsTimer.Start();
        _drawer = new NotificationDrawer(_drawerModel, _options);
        _island.RegisterOwnedWindow(_drawer);
        EventHandler onChanged = (_, _) => Dispatcher.BeginInvoke(RefreshDrawer);
        notifications.Changed += onChanged;
        _drawer.ClearAllRequested += (_, _) => notifications.ClearAll();
        _drawer.SettingsRequested += (_, _) => ShowSettings();
        _drawer.Closed += (_, _) =>
        {
            controlsTimer.Stop();
            notifications.Changed -= onChanged;
            _drawer = null;
            _drawerModel = null;
        };
        if (fromEdge)
        {
            // Opened by the screen edge, maybe without the focus: it closes when the pointer moves away.
            _drawer.CloseWhenPointerLeaves();
        }

        _drawer.ShowOn(_island.CurrentMonitor);
    }

    private void RefreshDrawer()
    {
        if (_drawerModel is null || _notifications is null)
        {
            return;
        }

        _drawerModel.Update(_notifications.Current, _notifications.Prefs, _notifications.Access, _notifications.IsRunning, DateTimeOffset.Now);
    }

    /// <summary>Opens (or brings forward) the settings window (BLUEPRINT §8.7).</summary>
    private void ShowSettings()
    {
        if (_island is null || _controller is null || _host is null || _options is null || _calls is null)
        {
            return;
        }

        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var controller = _controller;
        var island = _island;
        var options = _options;
        var calls = _calls;
        var host = _host;
        var notifications = _notifications;
        _settingsWindow = new Settings.SettingsWindow(new Settings.SettingsContext
        {
            Get = () => controller.Settings,
            SaveAndApply = change =>
            {
                controller.SaveSettings(s => change(s).Normalized());
                options.Apply(controller.Settings);
                controller.HideWhenSourceAppInFront = controller.Settings.HideWhenSourceAppInFront;
                controller.NotificationsDuringWindowsQuiet = controller.Settings.NotificationsDuringWindowsQuiet;
                controller.SideIsland = options.SideIsland;
                if (controller.Dashboard is { } dashboard)
                {
                    dashboard.ShowCalendar = controller.Settings.PanelCalendar;
                    dashboard.ShowMirror = controller.Settings.PanelCameraMirror;
                }

                notifications?.SetPrefs(PrefsFrom(controller.Settings));
                island.ApplyOptions();
                controller.Refresh();
            },
            Providers = () => host.Providers,
            SetProviderEnabled = controller.SetProviderEnabled,
            HiddenProviders = controller.HiddenProviders,
            SdkApps = () => controller.SdkApps?.Invoke() ?? [],
            SetSdkAppBlocked = (key, blocked) => controller.SetSdkAppBlocked?.Invoke(key, blocked),
            SetCallApps = calls.SetApps,
            DataFolder = Path.GetDirectoryName(IslandSettingsStore.DefaultPath)!,
            CreateSupportFile = CreateSupportBundle,
            NoticesPath = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.txt"),
            Notifications = notifications is null ? null : new Settings.NotificationSettingsContext
            {
                Status = () => new Settings.NotificationStatus(
                    IdentityPackage.IsShipped, IdentityPackage.IsRegistered(), IdentityPackage.HasIdentity,
                    notifications.IsRunning ? NotificationAccess.Allowed : UserNotificationSource.CurrentAccess(), notifications.IsRunning),
                TurnOnAsync = async () =>
                {
                    var result = await IdentityPackage.RegisterAsync();
                    if (result.Succeeded)
                    {
                        controller.SetProviderEnabled(NotificationProvider.ProviderId, true);
                        Restart("--settings", "--allow-notifications");
                    }

                    return result;
                },
                RequestAccessAsync = RequestNotificationAccessAsync,
                TurnOffAsync = async () =>
                {
                    // Removing the package Windows runs this Island under closes this Island, so the replacement is
                    // started first; it waits until this process has exited.
                    var replacement = IdentityPackage.HasIdentity && StartReplacement("--settings");
                    var result = await IdentityPackage.UnregisterAsync();
                    if (result.Succeeded && !replacement)
                    {
                        Restart("--settings");
                    }
                    else if (replacement)
                    {
                        Shutdown(0);
                    }

                    return result;
                },
                IsShown = () => controller.Settings.IsEnabled(NotificationProvider.ProviderId, true),
                SetShown = shown => controller.SetProviderEnabled(NotificationProvider.ProviderId, shown),
                Apps = () => notifications.Current
                    .Select(n => new NotificationAppSetting(n.AppId, n.AppName))
                    .Concat(controller.Settings.NotificationsBlockedApps)
                    .Where(a => a.Id.Length > 0)
                    .DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList(),
                OpenDrawer = () => ToggleDrawer(forceOpen: true),
            },
        });
        island.RegisterOwnedWindow(_settingsWindow);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        foreach (var wait in _waits)
        {
            wait.Unregister(null);
        }

        foreach (var handle in _events)
        {
            handle.Dispose();
        }

        _drawer?.Close();
        _edgeHandle?.Close();
        _host?.StopAll();
        _controller?.Dispose();
        _levels?.Dispose();
        _capabilities?.Dispose();
        _island?.Close();
        if (_instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
        }

        Log.Information("IrisAura Island exiting");
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    /// <summary>
    /// Logs to %LocalAppData%\IrisAura\logs (BLUEPRINT §0.2, §4): 7 daily files, 5 MB cap each.
    /// Never logs notification content, media titles, file names or other user content.
    /// </summary>
    private static void ConfigureLogging()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IrisAura", "logs");
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(directory, "island-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                fileSizeLimitBytes: 5_000_000,
                rollOnFileSizeLimit: true)
            .CreateLogger();
        Log.Information("IrisAura Island starting, version {Version}", typeof(App).Assembly.GetName().Version);
    }

    private void Listen(string eventName, Action action)
    {
        var handle = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        _events.Add(handle);
        _waits.Add(ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => Dispatcher.BeginInvoke(action), null, Timeout.Infinite, false));
    }

    private void ShowDebugPanel()
    {
        if (_island is null || _controller is null || _debugProvider is null || _host is null || _options is null)
        {
            return;
        }

        if (_debugPanel is null)
        {
            _debugPanel = new DebugPanelWindow(_island, _controller, _debugProvider, _host, _options);
            _debugPanel.Closed += (_, _) => _debugPanel = null;
            _debugPanel.Show();
        }
        else
        {
            _debugPanel.Activate();
        }
    }

    /// <summary>Writes a redacted support file (Phase 9); false when it could not be written.</summary>
    private static bool CreateSupportBundle(string path)
    {
        try
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IrisAura");
            SupportBundle.Create(
                path,
                new SupportSources(Path.Combine(local, "logs"), CrashReporter.DefaultFolder, IslandSettingsStore.DefaultPath),
                Redactor.ForCurrentUser,
                SupportBundle.DescribeSystem());
            Log.Information("Support file created");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Warning("Support file could not be created ({Error})", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Exit codes: 0 valid, 1 usage, 2 rejected (reason on standard output).</summary>
    private static int VerifyUpdate(string[] args, int index)
    {
        if (index + 2 >= args.Length)
        {
            return 1;
        }

        var pinned = args.Select((a, i) => (a, i)).Where(x => x.a.Equals("--trust-thumbprint", StringComparison.OrdinalIgnoreCase) && x.i + 1 < args.Length)
            .Select(x => args[x.i + 1]).ToList();
        try
        {
            var manifest = File.ReadAllBytes(args[index + 1]);
            var signature = Convert.FromBase64String(File.ReadAllText(args[index + 1] + ".sig").Trim());
            var installed = typeof(App).Assembly.GetName().Version ?? new Version(0, 0);
            var result = Update.UpdateVerifier.Verify(manifest, signature, args[index + 2], installed, Update.UpdateKeys.All,
                msi => Update.Authenticode.Check(msi, pinned));
            File.WriteAllText(args[index + 1] + ".verify.txt", $"{result.Verdict}: {result.Detail}{Environment.NewLine}");
            return result.IsValid ? 0 : 2;
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
        {
            File.WriteAllText(args[index + 1] + ".verify.txt", $"Error: {ex.GetType().Name}{Environment.NewLine}");
            return 2;
        }
    }

    /// <summary>Asks this user's running Island to quit and waits up to 10 s for it (uninstall cleanup).</summary>
    private static void StopRunningIsland()
    {
        Signal(QuitEventName);
        var session = Process.GetCurrentProcess().SessionId;
        for (var i = 0; i < 50; i++)
        {
            var others = Process.GetProcessesByName("IrisAura.Island")
                .Where(p => p.Id != Environment.ProcessId && p.SessionId == session).ToList();
            var running = others.Count > 0;
            others.ForEach(p => p.Dispose());
            if (!running)
            {
                return;
            }

            Thread.Sleep(200);
        }
    }

    private static void Signal(string eventName)
    {
        if (EventWaitHandle.TryOpenExisting(eventName, out var handle))
        {
            using (handle)
            {
                handle.Set();
            }
        }
    }
}
