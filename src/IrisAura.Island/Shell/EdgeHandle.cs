using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using static IrisAura.Island.Interop.NativeMethods;

namespace IrisAura.Island.Shell;

/// <summary>
/// The small glass tab at the right screen edge (owner request 2026-12-01; ADR 0018): it appears when the pointer reaches
/// the edge, and clicking it (or hovering it for a moment) opens the controls and notifications panel. It hides again
/// when the pointer moves away. A top-most tool window that never takes the focus until clicked.
/// </summary>
public sealed class EdgeHandle : Window
{
    public const double WidthDip = 18;
    public const double HeightDip = 96;
    private static readonly TimeSpan HideAfter = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan HoverOpens = TimeSpan.FromMilliseconds(600);

    private readonly DispatcherTimer _timer;
    private readonly Border _tab;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private TimeSpan? _awaySince;
    private TimeSpan? _overSince;

    public EdgeHandle()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Title = "IrisAura Island panel tab";
        Cursor = Cursors.Hand;

        _tab = new Border
        {
            CornerRadius = new CornerRadius(9, 0, 0, 9),
            Background = (Brush)FindResource("Aura.Glass"),
            BorderBrush = (Brush)FindResource("Aura.Glass.Edge"),
            BorderThickness = new Thickness(1, 1, 0, 1),
            Child = new Viewbox
            {
                Width = 12,
                Height = 12,
                Child = new Path
                {
                    Width = 24,
                    Height = 24,
                    Stretch = Stretch.None,
                    Fill = (Brush)FindResource("Aura.Frost"),
                    Data = (Geometry)FindResource("Aura.Glyph.ChevronLeft"),
                },
            },
        };
        System.Windows.Automation.AutomationProperties.SetName(_tab, "Open controls and notifications");
        Content = _tab;
        MouseLeftButtonUp += (_, _) => Open(clicked: true);

        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => Watch();
    }

    /// <summary>Open the panel: <see langword="true"/> when clicked (the panel may take the focus), false when hovered.</summary>
    public event EventHandler<bool>? OpenRequested;

    /// <summary>Shows the tab on the right edge of <paramref name="monitor"/>, centred on <paramref name="y"/> (pixels).</summary>
    public void ShowAt(MonitorDescriptor monitor, int y)
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        Win32Shell.UpdateExtendedStyle(hwnd, WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, WS_EX_APPWINDOW);
        var rect = Placement(monitor, y);
        if (!IsVisible)
        {
            Show();
        }

        SetWindowPos(hwnd, HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, SWP_NOACTIVATE);
        _awaySince = null;
        _overSince = null;
        _timer.Start();
    }

    /// <summary>Tab rectangle in pixels: flush with the work area's right edge, centred on the pointer, kept inside it.</summary>
    public static PixelRect Placement(MonitorDescriptor monitor, int y)
    {
        var work = monitor.WorkArea;
        var width = (int)Math.Round(WidthDip * monitor.Scale);
        var height = (int)Math.Round(HeightDip * monitor.Scale);
        var top = Math.Clamp(y - (height / 2), work.Top, Math.Max(work.Top, work.Bottom - height));
        return new PixelRect(monitor.Bounds.Right - width, top, width, height);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }

    private void Open(bool clicked)
    {
        _timer.Stop();
        Hide();
        OpenRequested?.Invoke(this, clicked);
    }

    private void Watch()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0 || !IsVisible)
        {
            _timer.Stop();
            return;
        }

        var rect = Win32Shell.WindowRect(hwnd);
        var (x, y) = Win32Shell.CursorPosition();
        var near = x >= rect.Left - (int)(48 * VisualTreeHelper.GetDpi(this).DpiScaleX) && y >= rect.Top - 40 && y <= rect.Bottom + 40;
        var over = rect.Contains(x, y);
        var now = _clock.Elapsed;

        _overSince = over ? _overSince ?? now : null;
        if (_overSince is { } since && now - since >= HoverOpens)
        {
            Open(clicked: false);
            return;
        }

        _awaySince = near ? null : _awaySince ?? now;
        if (_awaySince is { } away && now - away >= HideAfter)
        {
            _timer.Stop();
            Hide();
        }
    }
}
