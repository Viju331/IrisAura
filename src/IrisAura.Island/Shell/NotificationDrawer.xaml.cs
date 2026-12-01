using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using IrisAura.Island.Views;
using static IrisAura.Island.Interop.NativeMethods;

namespace IrisAura.Island.Shell;

/// <summary>
/// The notification drawer (ADR 0015). A normal (not layered) top-most tool window, so Windows 11 can give it the
/// documented acrylic system backdrop; on Windows 10, or when Windows refuses the backdrop, it uses a solid dark
/// surface. It closes on Esc, on the close button, and when it loses focus. Nothing in it is logged.
/// </summary>
public partial class NotificationDrawer : Window
{
    public const double WidthDip = 392;
    public const double MarginDip = 12;

    private bool _backdrop;
    private bool _closingAnimated;

    public NotificationDrawer(NotificationDrawerViewModel model, IslandOptions options)
    {
        Options = options;
        InitializeComponent();
        DataContext = model;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        Deactivated += (_, _) =>
        {
            if (IsVisible && !_closingAnimated)
            {
                Close(); // a click elsewhere closes it, like the Windows notification centre
            }
        };
    }

    /// <summary>"Open notification settings" was clicked.</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>"Clear all" was clicked.</summary>
    public event EventHandler? ClearAllRequested;

    public IslandOptions Options { get; }

    /// <summary>Whether Windows accepted the acrylic backdrop (diagnostics).</summary>
    public bool HasBackdrop => _backdrop;

    /// <summary>
    /// Closes the drawer once the pointer has been away from it (and the screen edge it came from) for 0.7 s, unless the
    /// user is typing in it. Used when the screen edge opened it, which may not give it the focus.
    /// </summary>
    public void CloseWhenPointerLeaves()
    {
        TimeSpan? awaySince = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120),
        };
        timer.Tick += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == 0)
            {
                return;
            }

            var rect = Win32Shell.WindowRect(hwnd);
            var (x, y) = Win32Shell.CursorPosition();
            var over = x >= rect.Left && y >= rect.Top && y < rect.Bottom; // includes the strip up to the screen edge
            if (over || IsKeyboardFocusWithin)
            {
                awaySince = null;
                return;
            }

            awaySince ??= clock.Elapsed;
            if (clock.Elapsed - awaySince.Value > TimeSpan.FromMilliseconds(700))
            {
                timer.Stop();
                Close();
            }
        };
        Closed += (_, _) => timer.Stop();
        timer.Start();
    }

    /// <summary>Shows the drawer at the right edge of <paramref name="monitor"/> and gives it the focus.</summary>
    public void ShowOn(MonitorDescriptor monitor)
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var rect = PlacementCalculator.Drawer(monitor, WidthDip, MarginDip);
        SetWindowPos(hwnd, HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, SWP_NOACTIVATE);
        Show();
        SetWindowPos(hwnd, HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, 0); // after a DPI change on Show
        Activate();
        Focus();
        AnimateIn();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32Shell.UpdateExtendedStyle(hwnd, WS_EX_TOOLWINDOW, WS_EX_APPWINDOW);
        _backdrop = TryApplyBackdrop(hwnd);
        if (!_backdrop)
        {
            Veil.Background = (Brush)FindResource("Aura.Glass.Solid");
        }
    }

    /// <summary>
    /// Dark mode, rounded corners and the acrylic system backdrop (DwmSetWindowAttribute, Windows 11 build 22621+).
    /// Returns false when Windows does not support or refuses it.
    /// </summary>
    private static bool TryApplyBackdrop(nint hwnd)
    {
        try
        {
            var dark = 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            var corners = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));
            if (Environment.OSVersion.Version.Build < 22621)
            {
                return false;
            }

            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            {
                target.BackgroundColor = Colors.Transparent;
            }

            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);
            var backdrop = DWMSBT_TRANSIENTWINDOW;
            return DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) == 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private bool ReducedMotion => Options.ReducedMotion switch
    {
        ReducedMotionMode.On => true,
        ReducedMotionMode.Off => false,
        _ => !SystemParameters.ClientAreaAnimation,
    };

    private void AnimateIn()
    {
        if (ReducedMotion)
        {
            Body.Opacity = 1;
            Slide.X = 0;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(36, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        Body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnClearAll(object sender, RoutedEventArgs e) => ClearAllRequested?.Invoke(this, EventArgs.Empty);

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        _closingAnimated = true; // the settings window takes the focus; do not treat that as "clicked elsewhere" twice
        SettingsRequested?.Invoke(this, EventArgs.Empty);
        Close();
    }
}
