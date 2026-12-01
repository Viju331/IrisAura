using System.IO;
using System.Text.Json;
using System.Windows.Media;
using FluentAssertions;
using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Notifications;
using IrisAura.Island.Settings;
using IrisAura.Island.Shell;
using IrisAura.Island.Views;

namespace IrisAura.Island.Tests;

/// <summary>
/// Notifications on the Island (BLUEPRINT §8.6.9; ADR 0015): banners for new notifications only, blocked apps,
/// hidden content, the drawer's grouping, settings, placement and the glass tokens. Uses a fake source: no real
/// notifications are read in tests.
/// </summary>
public sealed class NotificationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    private static NotificationItem Item(uint id, string app = "chat", int minutes = 0, string? title = "Title", string? body = "Body") =>
        new(id, $"{app}!App", app, title, body, T0.AddMinutes(minutes));

    // ---------------------------------------------------------------- rules

    [Fact]
    public void Added_returns_unknown_notifications_oldest_first()
    {
        var known = new HashSet<uint> { 1 };
        var added = NotificationRules.Added(known, [Item(3, minutes: 5), Item(1), Item(2, minutes: 1)]);

        added.Select(n => n.Id).Should().Equal(2u, 3u);
    }

    [Fact]
    public void Banners_skip_blocked_apps_and_keep_only_the_newest()
    {
        var prefs = new NotificationPrefs(false, new HashSet<string>(["mail!App"], StringComparer.OrdinalIgnoreCase));
        var banners = NotificationRules.BannersFor([Item(1, "chat", 1), Item(2, "mail", 3), Item(3, "chat", 2)], prefs);

        banners.Select(n => n.Id).Should().Equal(3u);
    }

    [Fact]
    public void Hidden_content_shows_only_the_app_and_a_neutral_line()
    {
        var item = Item(1, title: "Your code is 123456", body: "Do not share it");

        NotificationRules.Display(item, hideContent: true).Should().Be((NotificationRules.HiddenText, (string?)null));
        NotificationRules.Accessible(item, hideContent: true).Should().Be("Notification from chat").And.NotContain("123456");
    }

    [Fact]
    public void Display_uses_the_first_line_and_falls_back_to_the_app_name()
    {
        NotificationRules.Display(Item(1, body: "\n  first  \nsecond"), false).Should().Be(("Title", (string?)"first"));
        NotificationRules.Display(Item(1, title: " ", body: null), false).Should().Be(("chat", (string?)null));
    }

    [Theory]
    [InlineData(0.5, "now")]
    [InlineData(5, "5 min")]
    [InlineData(150, "2 h")]
    [InlineData(3000, "2 d")]
    public void Age_is_short(double minutes, string expected) =>
        NotificationRules.Age(T0, T0.AddMinutes(minutes)).Should().Be(expected);

    // ---------------------------------------------------------------- provider

    [Fact]
    public async Task Existing_notifications_do_not_pop_up_but_new_ones_do()
    {
        var source = new FakeSource(Item(1), Item(2, minutes: 1));
        var provider = new NotificationProvider(() => source);
        var sink = new Sink();
        provider.Start(sink);
        await provider.PollAsync();

        sink.Started.Should().BeEmpty("notifications already in the centre are shown only in the drawer");
        provider.Current.Select(n => n.Id).Should().Equal(2u, 1u);

        source.Items.Add(Item(3, minutes: 2));
        await provider.PollAsync();

        var banner = sink.Started.Should().ContainSingle().Subject;
        banner.Id.Should().Be("n-3");
        banner.Kind.Should().Be(Activities.ActivityKind.Notification);
        banner.SourceAppId.Should().Be("chat!App");
        banner.View.Should().BeOfType<NotificationVisual>();
        provider.Stop();
    }

    [Fact]
    public async Task A_notification_dismissed_elsewhere_ends_its_banner()
    {
        var source = new FakeSource();
        var provider = new NotificationProvider(() => source);
        var sink = new Sink();
        provider.Start(sink);
        await provider.PollAsync();
        source.Items.Add(Item(7));
        await provider.PollAsync();

        source.Items.Clear();
        await provider.PollAsync();

        sink.Ended.Should().Contain("n-7");
        provider.Current.Should().BeEmpty();
        provider.Stop();
    }

    [Fact]
    public async Task Remove_and_clear_go_to_windows_and_leave_blocked_apps_alone()
    {
        var source = new FakeSource(Item(1, "chat"), Item(2, "mail"), Item(3, "chat"));
        var provider = new NotificationProvider(() => source,
            new NotificationPrefs(false, new HashSet<string>(["mail!App"], StringComparer.OrdinalIgnoreCase)));
        provider.Start(new Sink());
        await provider.PollAsync();

        provider.Current.Select(n => n.Id).Should().BeEquivalentTo([1u, 3u], "blocked apps are not in the drawer");
        provider.Remove(1);
        source.Removed.Should().Equal(1u);

        provider.ClearAll();
        source.Removed.Should().Equal(1u, 3u);
        source.Cleared.Should().BeFalse("the blocked app's notification stays in Windows");
        provider.Stop();
    }

    [Fact]
    public void Without_access_the_provider_reports_itself_unavailable()
    {
        var provider = new NotificationProvider(() => new UnavailableNotificationSource());
        var sink = new Sink();

        provider.Start(sink);

        sink.Unavailable.Should().Contain("Settings");
        provider.IsRunning.Should().BeFalse();
        provider.Access.Should().Be(NotificationAccess.NoIdentity);
    }

    [Fact]
    public async Task Change_events_drive_updates_with_only_a_slow_safety_poll()
    {
        var source = new FakeSource { HasChangeEvents = true };
        var provider = new NotificationProvider(() => source);
        var sink = new Sink();
        provider.Start(sink);
        await provider.PollAsync();

        source.Items.Add(Item(9));
        source.RaiseChanged();
        await WaitUntil(() => sink.Started.Count == 1);

        sink.Started.Single().Id.Should().Be("n-9");
        NotificationProvider.EventPollInterval.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(10));
        NotificationProvider.FallbackPollInterval.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(2), "a read costs ~11 ms CPU");
        provider.Stop();
    }

    [Fact]
    public void Banner_carries_no_content_when_hidden()
    {
        var spec = NotificationProvider.BannerFor(Item(4, title: "secret", body: "text"), hideContent: true);

        spec.Compact.TrailingText.Should().Be(NotificationRules.HiddenText);
        spec.Expanded!.Title.Should().Be(NotificationRules.HiddenText);
        spec.Expanded.Subtitle.Should().BeNull();
        spec.AccessibleText.Should().NotContain("secret");
    }

    // ---------------------------------------------------------------- drawer, settings, placement

    [Fact]
    public void Drawer_groups_by_app_newest_group_first()
    {
        var groups = NotificationDrawerViewModel.Group([Item(1, "chat", 1), Item(2, "mail", 5), Item(3, "chat", 9)]);

        groups.Select(g => g.AppName).Should().Equal("chat", "mail");
        groups[0].Items.Select(n => n.Id).Should().Equal(3u, 1u);
    }

    [Fact]
    public void Drawer_view_model_hides_content_and_explains_why_it_is_off() => StaThread.Run(() =>
    {
        var model = new NotificationDrawerViewModel(_ => { }, _ => { }, _ => { });
        model.Update([Item(1, title: "secret")], new NotificationPrefs(true, new HashSet<string>()), NotificationAccess.Allowed, running: true, T0);

        model.Groups.Single().Rows.Single().Title.Should().Be(NotificationRules.HiddenText);
        model.Summary.Should().Be("1 notification");

        model.Update([], NotificationPrefs.Default, NotificationAccess.NoIdentity, running: false, T0);
        model.IsAvailable.Should().BeFalse();
        model.IsEmpty.Should().BeFalse();
        model.StatusText.Should().Contain("not turned on");
    });

    [Fact]
    public void Drawer_sits_at_the_right_edge_of_the_work_area_within_margins()
    {
        var monitor = new MonitorDescriptor(1, new PixelRect(0, 0, 2880, 1800), new PixelRect(0, 0, 2880, 1752), 1.5, true);

        var rect = PlacementCalculator.Drawer(monitor, 392, 12);

        rect.Should().Be(new PixelRect(2880 - 18 - 588, 18, 588, 1752 - 36));
    }

    [Fact]
    public void Status_sentence_matches_each_step()
    {
        new NotificationStatus(true, false, false, NotificationAccess.NoIdentity, false).Describe().Should().StartWith("Off.");
        new NotificationStatus(false, false, false, NotificationAccess.NoIdentity, false).Describe().Should().Contain("missing");
        new NotificationStatus(true, true, false, NotificationAccess.NoIdentity, false).Describe().Should().Contain("restart");
        new NotificationStatus(true, true, true, NotificationAccess.Unspecified, false).Describe().Should().Contain("Allow access");
        new NotificationStatus(true, true, true, NotificationAccess.Allowed, true).Describe().Should().StartWith("On:");
    }

    [Fact]
    public void Deployment_errors_are_explained_without_paths()
    {
        IdentityPackage.Explain(unchecked((int)0x800B0109)).Should().Contain("Trusted People");
        IdentityPackage.Explain(unchecked((int)0x80004005)).Should().Contain("0x80004005");
    }

    [Fact]
    public void Settings_default_to_glass_and_normalise_blocked_apps()
    {
        var settings = new IslandSettings
        {
            NotificationsBlockedApps = [new("a!App", "A"), new("A!APP", "A again"), new(" ", "blank")],
        }.Normalized();

        settings.GlassAppearance.Should().BeTrue();
        settings.NotificationsHideContent.Should().BeFalse();
        settings.NotificationsBlockedApps.Should().ContainSingle().Which.Name.Should().Be("A");
    }

    [Fact]
    public void Settings_never_store_notification_content()
    {
        var json = JsonSerializer.Serialize(new IslandSettings { NotificationsBlockedApps = [new("chat!App", "Chat")] });

        json.Should().NotContainAny("Title", "Body", "Text\"");
    }

    [Fact]
    public void Glass_tokens_are_translucent_brand_colours() => StaThread.Run(() =>
    {
        var brand = (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(
            new Uri("/IrisAura.Theme;component/Themes/Brand.xaml", UriKind.Relative));
        var glass = ((SolidColorBrush)brand["Aura.Glass"]).Color;
        var frost = (Color)brand["Aura.Frost.Color"];

        glass.A.Should().BeInRange((byte)0xC0, (byte)0xF0, "readable over any wallpaper, yet see-through");
        (glass.R, glass.G, glass.B).Should().Be((0, 0, 0), "Aura.Void with alpha");
        ((LinearGradientBrush)brand["Aura.Glass.Edge"]).GradientStops
            .Should().OnlyContain(s => s.Color.R == frost.R && s.Color.G == frost.G && s.Color.B == frost.B);
    });

    [Fact]
    public void Notification_view_tints_from_the_app_icon() => StaThread.Run(() =>
    {
        var icon = SolidPng(Color.FromRgb(0x20, 0xC0, 0x60));
        var item = Item(1) with { AppIcon = icon };
        var spec = NotificationProvider.BannerFor(item, false);
        var activity = new IslandActivity(spec.Id, spec.Kind, 80, true, TimeSpan.FromSeconds(4), spec.SourceAppId, spec.Compact, spec.Expanded, T0)
        {
            ProviderId = NotificationProvider.ProviderId,
            View = spec.View,
            AccessibleText = spec.AccessibleText,
        };

        var view = new NotificationActivityView(activity);

        view.HasIcon.Should().BeTrue();
        view.Accent.Should().NotBeNull();
        view.Accent!.Value.G.Should().BeGreaterThan(view.Accent.Value.R);
        view.Title.Should().Be("Title");
    });

    private static byte[] SolidPng(Color color)
    {
        var pixels = Enumerable.Range(0, 16 * 16).SelectMany(_ => new[] { color.B, color.G, color.R, (byte)255 }).ToArray();
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 250 && !condition(); i++) // up to 5 s: the full build runs the suites on a busy machine
        {
            await Task.Delay(20);
        }
    }

    private sealed class FakeSource(params NotificationItem[] items) : INotificationSource
    {
        public List<NotificationItem> Items { get; } = [.. items];

        public List<uint> Removed { get; } = [];

        public bool Cleared { get; private set; }

        public NotificationAccess Access => NotificationAccess.Allowed;

        public bool HasChangeEvents { get; init; }

        public event EventHandler? Changed;

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        public Task<IReadOnlyList<NotificationItem>> GetAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<NotificationItem>>([.. Items.OrderBy(i => i.Created)]);

        public void Remove(uint id)
        {
            Removed.Add(id);
            Items.RemoveAll(i => i.Id == id);
        }

        public void Clear()
        {
            Cleared = true;
            Items.Clear();
        }

        public void Dispose()
        {
        }
    }

    private sealed class Sink : Activities.IActivitySink
    {
        private readonly object _gate = new();
        private readonly List<Activities.ActivitySpec> _started = [];
        private readonly List<string> _ended = [];

        public List<Activities.ActivitySpec> Started
        {
            get
            {
                lock (_gate)
                {
                    return [.. _started];
                }
            }
        }

        public List<string> Ended
        {
            get
            {
                lock (_gate)
                {
                    return [.. _ended];
                }
            }
        }

        public string? Unavailable { get; private set; }

        public void Start(Activities.ActivitySpec spec)
        {
            lock (_gate)
            {
                _started.Add(spec);
            }
        }

        public void Update(Activities.ActivityUpdate update)
        {
        }

        public void End(string id, string? finalText = null, TimeSpan? dismissAfter = null)
        {
            lock (_gate)
            {
                _ended.Add(id);
            }
        }

        public void ReportFailure(Exception error) => throw error;

        public void ReportUnavailable(string reason) => Unavailable = reason;
    }
}
