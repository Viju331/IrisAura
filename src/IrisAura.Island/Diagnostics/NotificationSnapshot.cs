using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Notifications;
using IrisAura.Island.Shell;
using IrisAura.Island.Views;

namespace IrisAura.Island.Diagnostics;

/// <summary>
/// <c>--notifications-snapshot FILE</c> (ADR 0015 evidence): renders the glass notification banner and the drawer with
/// SAMPLE notifications (made-up apps and text) over a sample background to a PNG. Reads no real notifications and no
/// settings. The drawer's acrylic backdrop cannot be captured off screen, so the image shows its dark veil.
/// </summary>
internal static class NotificationSnapshot
{
    public static void Render(string path)
    {
        var templates = (ResourceDictionary)Application.LoadComponent(
            new Uri("/IrisAura.Island;component/Views/ActivityTemplates.xaml", UriKind.Relative));
        var now = DateTimeOffset.Now;
        NotificationItem[] items =
        [
            new(1, "sample.chat!App", "Chat", "Priya", "Lunch at 1? I booked the usual place.", now.AddMinutes(-2), Icon(Color.FromRgb(0x2E, 0xC4, 0x6B))),
            new(2, "sample.chat!App", "Chat", "Design team", "New mock-ups are in the shared folder", now.AddMinutes(-26), Icon(Color.FromRgb(0x2E, 0xC4, 0x6B))),
            new(3, "sample.mail!App", "Mail", "Invoice #2041", "Your invoice is ready to download", now.AddMinutes(-9), Icon(Color.FromRgb(0x2F, 0x7C, 0xF6))),
            new(4, "sample.calendar!App", "Calendar", "Stand-up in 10 minutes", "Room 4 · 10:30–10:45", now.AddMinutes(-1), Icon(Color.FromRgb(0xF5, 0x8A, 0x1F))),
        ];

        // Sample "wallpaper" so the glass is visible.
        var stage = new Grid { Width = 1040, Height = 980 };
        stage.Background = new LinearGradientBrush(
            [
                new GradientStop((Color)Application.Current.FindResource("Aura.Indigo.Color"), 0),
                new GradientStop((Color)Application.Current.FindResource("Aura.Violet.Color"), 0.55),
                new GradientStop((Color)Application.Current.FindResource("Aura.Cyan.Color"), 1),
            ],
            new Point(0, 0),
            new Point(1, 1));

        // Banner on the glass pill, tinted with the icon colour (what IslandWindow paints).
        var spec = NotificationProvider.BannerFor(items[3], hideContent: false);
        var activity = new IslandActivity(spec.Id, spec.Kind, 80, true, TimeSpan.FromSeconds(4), spec.SourceAppId, spec.Compact, spec.Expanded, now)
        {
            ProviderId = NotificationProvider.ProviderId,
            View = spec.View,
        };
        var view = new NotificationActivityView(activity);
        stage.Children.Add(Pill(view, templates, 300, 24));

        // Same banner in the solid black look (glass off).
        var solid = Pill(view, templates, 300, 120, glass: false);
        stage.Children.Add(solid);

        // Compact pill (text only) with the side island: camera and microphone in use, a timer (owner request 2026-12-01).
        stage.Children.Add(SidePair(templates));

        // Drawer.
        var controls = new QuickControlsViewModel(new SampleControls());
        controls.Apply(new Providers.Controls.QuickState(WiFi: true, Bluetooth: true, Hotspot: false, EnergySaver: false, Volume: 0.62, Muted: false, Brightness: 70));
        var model = new NotificationDrawerViewModel(_ => { }, _ => { }, _ => { }) { Controls = controls };
        model.Update(items, NotificationPrefs.Default, NotificationAccess.Allowed, running: true, now);
        var drawer = new NotificationDrawer(model, new IslandOptions());
        var frame = (FrameworkElement)drawer.Content;
        drawer.Content = null;
        frame.DataContext = model;
        frame.Width = NotificationDrawer.WidthDip;
        frame.Margin = new Thickness(0, 12, 12, 12);
        frame.HorizontalAlignment = HorizontalAlignment.Right;
        stage.Children.Add(frame);

        stage.Measure(new Size(stage.Width, stage.Height));
        stage.Arrange(new Rect(0, 0, stage.Width, stage.Height));
        stage.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)stage.Width, (int)stage.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(stage);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static FrameworkElement Pill(NotificationActivityView view, ResourceDictionary templates, double left, double top, bool glass = true)
    {
        var accent = view.Accent ?? Colors.Transparent;
        var grid = new Grid
        {
            Width = IslandLayout.Banner.Width,
            Height = IslandLayout.Banner.Height,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(left - 200, top, 0, 0),
            Clip = new RectangleGeometry(new Rect(0, 0, IslandLayout.Banner.Width, IslandLayout.Banner.Height), 28, 28),
        };
        grid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(28),
            Background = (Brush)Application.Current.FindResource(glass ? "Aura.Glass" : "Aura.Void"),
            BorderThickness = new Thickness(1),
            BorderBrush = glass ? (Brush)Application.Current.FindResource("Aura.Glass.Edge") : Brushes.Transparent,
        });
        if (glass)
        {
            grid.Children.Add(new Border
            {
                Background = new RadialGradientBrush(
                    [new GradientStop(Color.FromArgb(0x70, accent.R, accent.G, accent.B), 0), new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1)])
                {
                    Center = new Point(0.1, 0.15),
                    GradientOrigin = new Point(0.1, 0.15),
                    RadiusX = 0.75,
                    RadiusY = 1.8,
                },
            });
            grid.Children.Add(new Border { Background = (Brush)Application.Current.FindResource("Aura.Glass.Sheen") });
        }

        grid.Children.Add(new ContentPresenter
        {
            Content = view,
            ContentTemplate = (DataTemplate)templates["Banner.NotificationActivityView"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        return grid;
    }

    private static FrameworkElement SidePair(ResourceDictionary templates)
    {
        var compact = IslandLayout.WithSide(IslandLayout.Compact, 3);
        var host = new Canvas { Width = IslandLayout.WindowWidth, Height = 60, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(60, 210, 0, 0) };
        var pill = IslandLayout.PillRect(compact);
        var side = IslandLayout.SideRect(compact)!.Value;
        var pillBorder = new Border
        {
            Width = pill.Width,
            Height = pill.Height,
            CornerRadius = new CornerRadius(pill.Height / 2),
            Background = (Brush)Application.Current.FindResource("Aura.Glass"),
            BorderBrush = (Brush)Application.Current.FindResource("Aura.Glass.Edge"),
            BorderThickness = new Thickness(1),
            Child = new Grid
            {
                Children =
                {
                    new TextBlock { Text = "Timer", Foreground = (Brush)Application.Current.FindResource("Aura.Frost"), FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "4:59", Foreground = (Brush)Application.Current.FindResource("Aura.Frost"), FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 0, 16, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        Canvas.SetLeft(pillBorder, pill.Left);
        Canvas.SetTop(pillBorder, pill.Top);
        host.Children.Add(pillBorder);

        IReadOnlyList<SideIcon> icons =
        [
            new("privacy:camera", SideIconBuilder.CameraGlyph, "Aura.Cyan", "Camera in use", true),
            new("privacy:mic", SideIconBuilder.MicGlyph, "Aura.Violet", "Microphone in use", true),
            new("timer", "Aura.Glyph.Timer", "Aura.Frost", "Timer", false),
        ];
        var views = SideIconView.Merge([], icons, reducedMotion: true, key => (Brush)Application.Current.FindResource(key));
        var list = new ItemsControl
        {
            ItemsSource = views,
            ItemTemplate = (DataTemplate)templates["SideIconTemplate"],
            ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(StackPanel)) { }),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ((FrameworkElementFactory)list.ItemsPanel.VisualTree).SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var sideBorder = new Border
        {
            Width = side.Width,
            Height = side.Height,
            CornerRadius = new CornerRadius(side.Height / 2),
            Background = (Brush)Application.Current.FindResource("Aura.Glass"),
            BorderBrush = (Brush)Application.Current.FindResource("Aura.Glass.Edge"),
            BorderThickness = new Thickness(1),
            Child = list,
        };
        Canvas.SetLeft(sideBorder, side.Left);
        Canvas.SetTop(sideBorder, side.Top);
        host.Children.Add(sideBorder);
        return host;
    }

    /// <summary>Quick controls that change nothing (sample render).</summary>
    private sealed class SampleControls : Providers.Controls.IQuickControls
    {
        public Task<Providers.Controls.QuickState> ReadAsync() => Task.FromResult(Providers.Controls.QuickState.Unknown);

        public Task<bool> SetRadioAsync(bool wifi, bool on) => Task.FromResult(true);

        public Task<bool> SetHotspotAsync(bool on) => Task.FromResult(true);

        public void SetVolume(double level)
        {
        }

        public void SetMuted(bool muted)
        {
        }

        public bool SetBrightness(int percent) => true;

        public void Open(string target)
        {
        }
    }

    /// <summary>A plain rounded square in one colour (sample app icon; no third-party artwork).</summary>
    private static byte[] Icon(Color color)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(4, 4, 56, 56), 14, 14);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)), null, new Point(32, 32), 11, 11);
        }

        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
