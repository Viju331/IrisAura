using FluentAssertions;
using IrisAura.Island.Providers.Controls;
using IrisAura.Island.Shell;
using IrisAura.Island.Views;

namespace IrisAura.Island.Tests;

/// <summary>Quick controls in the panel and the screen-edge tab (owner request 2026-12-01; ADR 0018). Fake Windows only.</summary>
public sealed class QuickControlsTests
{
    private static readonly QuickState Sample = new(WiFi: false, Bluetooth: true, Hotspot: null, EnergySaver: true, Volume: 0.4, Muted: false, Brightness: 70);

    [Fact]
    public void State_fills_tiles_and_sliders()
    {
        var model = new QuickControlsViewModel(new FakeControls());
        model.Apply(Sample);

        model.WiFi.IsOn.Should().BeFalse();
        model.WiFi.Status.Should().Be("Off");
        model.Bluetooth.IsOn.Should().BeTrue();
        model.Hotspot.IsAvailable.Should().BeFalse();
        model.Hotspot.Status.Should().Be("Not available");
        model.EnergySaver.IsOn.Should().BeTrue();
        model.Volume.Should().Be(40);
        model.Brightness.Should().Be(70);
        model.HasBrightness.Should().BeTrue();
        model.Pills.Select(p => p.Id).Should().Equal("wifi", "bluetooth", "hotspot");
        model.Squares.Should().HaveCount(4);
        model.Buttons.Should().HaveCount(4);
    }

    [Fact]
    public async Task Tapping_wifi_switches_the_radio_and_rereads_windows()
    {
        var fake = new FakeControls { State = Sample };
        var model = new QuickControlsViewModel(fake);
        model.Apply(Sample);

        model.WiFi.Command.Execute(null);
        await fake.Settled;

        fake.RadioCalls.Should().Equal((true, true));
        model.WiFi.IsOn.Should().BeTrue("the fake turned it on and the panel read it back");
    }

    [Fact]
    public void An_unavailable_toggle_opens_its_settings_page_instead()
    {
        var fake = new FakeControls();
        var model = new QuickControlsViewModel(fake);
        model.Apply(Sample);

        model.Hotspot.Command.Execute(null);

        fake.Opened.Should().Equal("ms-settings:network-mobilehotspot");
    }

    [Fact]
    public void Things_windows_cannot_switch_open_their_page_or_app()
    {
        var fake = new FakeControls();
        var model = new QuickControlsViewModel(fake);

        foreach (var tile in model.Squares.Concat(model.Buttons))
        {
            tile.IsToggle.Should().BeFalse();
            tile.Command.Execute(null);
        }

        fake.Opened.Should().OnlyContain(t => t.StartsWith("ms-settings", StringComparison.Ordinal) || t.EndsWith(".exe", StringComparison.Ordinal));
        fake.Opened.Should().Contain(["ms-settings:network-airplanemode", "ms-settings:nightlight", "LiveCaptions.exe", "DisplaySwitch.exe"]);
    }

    [Fact]
    public void Sliders_set_windows_and_are_not_pulled_back_while_being_dragged()
    {
        var clock = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var fake = new FakeControls();
        var model = new QuickControlsViewModel(fake, () => clock);
        model.Apply(Sample);

        model.Volume = 80;
        model.Brightness = 30;
        fake.Volume.Should().BeApproximately(0.8, 1e-9);
        fake.Brightness.Should().Be(30);

        model.Apply(Sample); // a refresh arrives mid-drag with the old values
        model.Volume.Should().Be(80);
        model.Brightness.Should().Be(30);

        clock += TimeSpan.FromSeconds(2);
        model.Apply(Sample);
        model.Volume.Should().Be(40, "after the drag Windows' value wins again");
    }

    [Fact]
    public void Mute_toggles()
    {
        var fake = new FakeControls();
        var model = new QuickControlsViewModel(fake);
        model.ToggleMute.Execute(null);

        fake.Muted.Should().BeTrue();
        model.IsMuted.Should().BeTrue();
    }

    [Fact]
    public void Edge_tab_sits_flush_right_centred_on_the_pointer_inside_the_work_area()
    {
        var monitor = new MonitorDescriptor(1, new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1032), 1.0, true);

        EdgeHandle.Placement(monitor, 500).Should().Be(new PixelRect(1920 - 18, 500 - 48, 18, 96));
        EdgeHandle.Placement(monitor, 5).Top.Should().Be(0);
        EdgeHandle.Placement(monitor, 1079).Bottom.Should().Be(1032);
    }

    private sealed class FakeControls : IQuickControls
    {
        private TaskCompletionSource _settled = new();

        public QuickState State { get; set; } = QuickState.Unknown;

        public List<(bool Wifi, bool On)> RadioCalls { get; } = [];

        public List<string> Opened { get; } = [];

        public double Volume { get; private set; }

        public bool Muted { get; private set; }

        public int Brightness { get; private set; }

        public Task Settled => _settled.Task;

        public Task<QuickState> ReadAsync()
        {
            var state = State;
            _settled.TrySetResult();
            return Task.FromResult(state);
        }

        public Task<bool> SetRadioAsync(bool wifi, bool on)
        {
            RadioCalls.Add((wifi, on));
            State = wifi ? State with { WiFi = on } : State with { Bluetooth = on };
            _settled = new TaskCompletionSource();
            return Task.FromResult(true);
        }

        public Task<bool> SetHotspotAsync(bool on) => Task.FromResult(true);

        public void SetVolume(double level) => Volume = level;

        public void SetMuted(bool muted) => Muted = muted;

        public bool SetBrightness(int percent)
        {
            Brightness = percent;
            return true;
        }

        public void Open(string target) => Opened.Add(target);
    }
}
