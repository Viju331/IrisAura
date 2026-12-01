using FluentAssertions;
using IrisAura.Island.Providers.Privacy;

namespace IrisAura.Island.Tests;

/// <summary>Camera use from Media Foundation's sensor activity monitor (KI-088).</summary>
public sealed class CameraActivityTests
{
    [Fact]
    public void The_camera_monitor_starts_and_stops_without_throwing()
    {
        using var reader = new CameraActivityReader(() => { });

        reader.ActiveCameraProcesses().Should().NotBeNull("unavailable on a PC without Media Foundation means empty, not an error");
    }

    [Fact]
    public void Camera_users_from_the_monitor_join_the_consent_store_list_once()
    {
        var store = new[] { CapabilityUsage.UserFromKey(@"C:#Apps#Meet.exe", nonPackaged: true) };

        var merged = CapabilityUsage.MergeCapture(store, ["Meet", "WindowsCamera"]);

        merged.Select(u => u.DisplayName).Should().BeEquivalentTo(["Meet", "WindowsCamera"]);
    }
}
