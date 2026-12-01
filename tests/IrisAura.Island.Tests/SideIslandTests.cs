using System.Windows;
using System.Windows.Media;
using FluentAssertions;
using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Devices;
using IrisAura.Island.Providers.Network;
using IrisAura.Island.Shell;
using IrisAura.Island.Views;
using IrisAura.Island.Views.Panel;

namespace IrisAura.Island.Tests;

/// <summary>
/// Side island (owner request 2026-12-01): camera / microphone in use and every running activity's icon in a small
/// island to the right of the main one; calendar and camera mirror off the panel by default.
/// </summary>
public sealed class SideIslandTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly ActivityManager _manager;

    public SideIslandTests() => _manager = new ActivityManager(_time);

    private ActivityLayout Arrange() => PriorityArbiter.Arrange(new ArbiterInput(_manager.Activities, _time.GetUtcNow()));

    private static ActivitySpec Indicator(string id, string glyph) =>
        new(id, ActivityKind.PrivacyIndicator, new CompactContent(LeadingGlyph: glyph, LeadingText: id), new ExpandedContent(id, "App"));

    [Fact]
    public void Camera_then_microphone_then_each_activity_in_display_order()
    {
        _manager.Start("privacy", Indicator("mic", SideIconBuilder.MicGlyph));
        _manager.Start("privacy", Indicator("camera", SideIconBuilder.CameraGlyph));
        _manager.Start("timers", Specs.Persistent("timer", ActivityKind.Timer));
        _manager.Start("media", Specs.Persistent("media", ActivityKind.Media));

        var icons = SideIconBuilder.Build(Arrange());

        icons.Select(i => i.Glyph).Should().Equal(SideIconBuilder.CameraGlyph, SideIconBuilder.MicGlyph, "Aura.Glyph.Timer", "Aura.Glyph.Play");
        icons[0].Brush.Should().Be("Aura.Cyan", "brand colour, not another platform's green");
        icons[1].Brush.Should().Be("Aura.Violet");
        icons.Take(2).Should().OnlyContain(i => i.PulseForever);
        icons.Skip(2).Should().OnlyContain(i => !i.PulseForever && i.Brush == "Aura.Frost");
    }

    [Fact]
    public void The_islands_own_camera_mirror_counts_as_camera_in_use() =>
        SideIconBuilder.Build(ActivityLayout.Empty, islandCameraInUse: true).Single().Key.Should().Be("privacy:camera");

    [Fact]
    public void Tones_colour_the_activity_icons()
    {
        _manager.Start("power", new ActivitySpec("low", ActivityKind.Custom,
            new CompactContent(LeadingGlyph: "Aura.Glyph.BatteryLow", Tone: ActivityTone.Alert)));

        SideIconBuilder.Build(Arrange()).Single().Brush.Should().Be("Aura.Error");
    }

    [Fact]
    public void More_icons_than_fit_end_with_a_count()
    {
        var icons = Enumerable.Range(0, 6).Select(i => new SideIcon($"k{i}", "Aura.Glyph.Device", "Aura.Frost", $"n{i}", false)).ToList();

        var (shown, more) = SideIconBuilder.Fit(icons);

        shown.Should().HaveCount(IslandLayout.SideMaxIcons - 1);
        more.Should().Be(6 - (IslandLayout.SideMaxIcons - 1));
    }

    [Fact]
    public void Merge_keeps_existing_views_so_a_pulse_does_not_restart() => StaThread.Run(() =>
    {
        var camera = new SideIcon("privacy:camera", SideIconBuilder.CameraGlyph, "Aura.Cyan", "Camera in use", true);
        var timer = new SideIcon("timer", "Aura.Glyph.Timer", "Aura.Frost", "Timer", false);
        Brush BrushFor(string key) => Brushes.White;

        var first = SideIconView.Merge([], [camera], reducedMotion: false, BrushFor);
        var second = SideIconView.Merge(first, [camera, timer], reducedMotion: false, BrushFor);

        second[0].Should().BeSameAs(first[0]);
        second[0].Pulse.Should().Be(SidePulse.Forever);
        second[1].Pulse.Should().Be(SidePulse.Intro);
        second[1].Margin.Left.Should().Be(IslandLayout.SideIconSpacing);
        SideIconView.Merge(second, [camera, timer], reducedMotion: true, BrushFor).Should().OnlyContain(v => v.Pulse == SidePulse.None);
    });

    [Fact]
    public void Side_island_sits_right_of_the_pill_and_the_pair_stays_centred()
    {
        var g = IslandLayout.WithSide(IslandLayout.Compact, 2);
        var pill = IslandLayout.PillRect(g);
        var side = IslandLayout.SideRect(g)!.Value;

        g.SideWidth.Should().Be(IslandLayout.SideWidth(2));
        side.Left.Should().Be(pill.Right + IslandLayout.SideGap);
        (pill.Left - 0).Should().BeApproximately(IslandLayout.WindowWidth - side.Right, 0.001, "pill + side island are centred together");
        side.Height.Should().Be(IslandLayout.SideHeight);
        side.Right.Should().BeLessThanOrEqualTo(IslandLayout.WindowWidth);

        var widest = IslandLayout.WithSide(IslandLayout.Compact, 10);
        IslandLayout.SideRect(widest)!.Value.Right.Should().BeLessThanOrEqualTo(IslandLayout.WindowWidth, "at most 4 slots fit the window");
        IslandLayout.WithSide(IslandLayout.Compact, 0).HasSide.Should().BeFalse();
    }

    [Fact]
    public void Panel_is_narrower_without_calendar_and_mirror() => StaThread.Run(() =>
    {
        var panel = new DashboardView(new FileShelfView(new FileShelfStore(System.IO.Path.GetTempFileName())), new CameraMirrorView(false))
        {
            ShowCalendar = false,
            ShowMirror = false,
        };

        panel.Geometry.Should().Be(IslandLayout.DashboardCompact);
        panel.CalendarColumn.Should().Be(new GridLength(0));
        panel.ShowCalendar = true;
        panel.Geometry.Should().Be(IslandLayout.Dashboard);
    });

    [Fact]
    public void Status_icons_never_take_the_pill_and_come_after_privacy_before_activities()
    {
        _manager.Start("network", NetworkRules.NetworkStatus(new NetworkState(NetworkKind.WiFi, true, 4, false, 0))!);
        _manager.Start("bluetooth", BluetoothActivities.Status("buds", "My Buds", DeviceCategory.Earbuds, 15));
        _manager.Start("timers", Specs.Persistent("timer", ActivityKind.Timer));
        _manager.Start("privacy", Indicator("mic", SideIconBuilder.MicGlyph));

        var layout = Arrange();
        layout.Main!.Id.Should().Be("timer", "status icons are not activities for the pill");
        var icons = SideIconBuilder.Build(layout);

        icons.Select(i => i.Glyph).Should().Equal(SideIconBuilder.MicGlyph, "Aura.Glyph.Wifi", "Aura.Glyph.Earbuds", "Aura.Glyph.Timer");
        icons[2].Level.Should().BeApproximately(0.15, 1e-9);
        icons[2].Brush.Should().Be("Aura.Error", "low battery");
        icons[2].Name.Should().Be("My Buds connected, battery 15 percent");
    }

    [Theory]
    [InlineData(true, false, 71u, NetworkKind.WiFi)]
    [InlineData(false, false, 71u, NetworkKind.WiFi)]
    [InlineData(false, false, 6u, NetworkKind.Ethernet)]
    [InlineData(false, true, 243u, NetworkKind.Cellular)]
    public void Connection_kind_comes_from_the_profile(bool wlan, bool wwan, uint iana, NetworkKind expected) =>
        NetworkRules.KindFor(wlan, wwan, iana).Should().Be(expected);

    [Fact]
    public void Network_icon_shows_kind_and_warns_without_internet()
    {
        NetworkRules.NetworkStatus(new NetworkState(NetworkKind.None, false, null, false, 0)).Should().BeNull();
        var ethernet = NetworkRules.NetworkStatus(new NetworkState(NetworkKind.Ethernet, true, null, false, 0))!;
        ethernet.Kind.Should().Be(ActivityKind.Status);
        ethernet.Compact.LeadingGlyph.Should().Be("Aura.Glyph.Ethernet");
        ethernet.AccessibleText.Should().Be("Ethernet connected");
        var offline = NetworkRules.NetworkStatus(new NetworkState(NetworkKind.WiFi, false, 2, false, 0))!;
        offline.Compact.Tone.Should().Be(ActivityTone.Alert);
        offline.AccessibleText.Should().Be("Wi-Fi connected, no internet, signal 2 of 5");
    }

    [Fact]
    public void Hotspot_icon_shows_the_number_of_connected_devices()
    {
        NetworkRules.HotspotStatus(new NetworkState(NetworkKind.Ethernet, true, null, false, 0)).Should().BeNull();
        var on = NetworkRules.HotspotStatus(new NetworkState(NetworkKind.Ethernet, true, null, true, 3))!;
        on.Compact.TrailingText.Should().Be("3");
        on.AccessibleText.Should().Be("Mobile hotspot on, 3 devices connected");

        _manager.Start("network", on);
        SideIconBuilder.Build(Arrange()).Single().Badge.Should().Be("3");
    }

    [Fact]
    public void Bluetooth_status_without_battery_has_no_ring()
    {
        var spec = BluetoothActivities.Status("mouse", "Desk mouse", DeviceCategory.Mouse, null);

        spec.Id.Should().Be("bt:mouse");
        spec.Compact.TrailingProgress.Should().BeNull();
        spec.AccessibleText.Should().Be("Desk mouse connected");
    }

    [Fact]
    public void Settings_defaults_match_the_owner_request()
    {
        var s = new IslandSettings();

        s.SideIsland.Should().BeTrue();
        s.NotificationEdge.Should().BeTrue();
        s.PanelCalendar.Should().BeFalse();
        s.PanelCameraMirror.Should().BeFalse();
        new IslandOptions().SideIsland.Should().BeFalse("the self-test measures the blueprint layout");
    }
}
