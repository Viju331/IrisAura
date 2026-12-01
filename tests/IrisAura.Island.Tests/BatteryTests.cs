using FluentAssertions;
using IrisAura.Island.Providers.Network;
using IrisAura.Island.Shell;

namespace IrisAura.Island.Tests;

/// <summary>Battery (owner request 2026-12-01): the Island wakes as rarely as it can while nothing happens.</summary>
public sealed class BatteryTests
{
    [Fact]
    public void Hover_near_the_island_stays_instant()
    {
        PollRules.Interval(near: true, stillFor: TimeSpan.FromMinutes(5), energySaver: true).Should().Be(PollRules.Near);
    }

    [Fact]
    public void A_moving_cursor_far_away_is_checked_ten_times_a_second()
    {
        PollRules.Interval(near: false, stillFor: TimeSpan.FromMilliseconds(500), energySaver: false).Should().Be(PollRules.Far);
        PollRules.Far.Should().Be(TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public void A_still_cursor_or_energy_saver_slows_checks_to_four_a_second()
    {
        PollRules.Interval(near: false, stillFor: PollRules.StillAfter, energySaver: false).Should().Be(PollRules.Idle);
        PollRules.Interval(near: false, stillFor: TimeSpan.Zero, energySaver: true).Should().Be(PollRules.Idle);
        PollRules.Idle.Should().Be(TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public void Network_is_event_driven_with_a_slow_safety_check()
    {
        NetworkRules.PollInterval(hotspotOn: false).Should().Be(TimeSpan.FromSeconds(30));
        NetworkRules.PollInterval(hotspotOn: true).Should().Be(TimeSpan.FromSeconds(5), "the hotspot client count has no event");
    }
}
