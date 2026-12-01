using System.Diagnostics;
using System.IO;
using System.Text.Json;
using IrisAura.Island.Providers.Privacy;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace IrisAura.Island.Diagnostics;

/// <summary>
/// <c>IrisAura.Island.exe --privacy-probe report.json [--seconds N] [--open-mic]</c> (KI-088 evidence): runs the camera / microphone
/// usage monitor for N seconds and records every change it reports. Records counts only, plus whether one of IrisAura's
/// own test processes (named "IrisAura.*", e.g. <c>IrisAura.Tools cameras --probe</c>) was among the users; other
/// apps' names are never recorded. With <c>--open-mic</c> the probe itself opens the default communications microphone
/// for 4 s after 3 s (packets are counted, audio is discarded; a window says so).
/// </summary>
internal static class PrivacyProbe
{
    public static async Task<int> RunAsync(string path, int seconds, bool openMic = false)
    {
        var events = new List<object>();
        var clock = Stopwatch.StartNew();
        using var monitor = new CapabilityUsageMonitor();
        static bool Ours(IReadOnlyList<CapabilityUser> users) =>
            users.Any(u => u.DisplayName.StartsWith("IrisAura.", StringComparison.OrdinalIgnoreCase));
        object Row(CapabilitySnapshot s) => new
        {
            ms = clock.ElapsedMilliseconds,
            microphoneUsers = s.Microphone.Count,
            cameraUsers = s.Camera.Count,
            irisAuraTestOnMicrophone = Ours(s.Microphone),
            irisAuraTestOnCamera = Ours(s.Camera),
        };

        monitor.Changed += (_, s) =>
        {
            lock (events)
            {
                events.Add(Row(s));
            }
        };
        monitor.Acquire();
        var initial = Row(monitor.Current);
        object? mic = null;
        if (openMic)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            mic = await OpenMicrophoneAsync(clock);
        }

        var left = TimeSpan.FromSeconds(seconds) - clock.Elapsed;
        if (left > TimeSpan.Zero)
        {
            await Task.Delay(left);
        }

        monitor.Release();

        var consentStore = CapabilityUsageMonitor.ReadSnapshot();
        object report;
        lock (events)
        {
            report = new
            {
                generatedAt = DateTimeOffset.Now.ToString("O"),
                windowsBuild = Environment.OSVersion.Version.ToString(),
                seconds,
                initial,
                microphoneTest = mic,
                changes = events.ToArray(),
                consentStoreNow = new { microphoneUsers = consentStore.Microphone.Count, cameraUsers = consentStore.Camera.Count },
            };
        }

        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static async Task<object> OpenMicrophoneAsync(Stopwatch clock)
    {
        var packets = 0;
        string? error = null;
        var openedAt = clock.ElapsedMilliseconds;
        var notice = new System.Windows.Window
        {
            Title = "IrisAura Island - microphone indicator test (audio is not recorded)",
            Width = 420,
            Height = 90,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
            Content = new System.Windows.Controls.TextBlock
            {
                Text = "Testing the microphone indicator for 4 seconds. Audio is discarded.",
                Margin = new System.Windows.Thickness(16),
            },
        };
        notice.Show();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var microphone = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            using var capture = new WasapiRecorderBuilder().WithDevice(microphone).WithSharedMode().Build();
            capture.DataAvailable += (buffer, flags, devicePosition, qpcPosition) => Interlocked.Increment(ref packets); // counted only; never read
            capture.RecordingStopped += (_, e) => error ??= e.Exception?.GetType().Name;
            capture.StartRecording();
            await Task.Delay(TimeSpan.FromSeconds(4));
            capture.StopRecording();
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
        }
        finally
        {
            notice.Close();
        }

        return new { openedAtMs = openedAt, closedAtMs = clock.ElapsedMilliseconds, packets, error };
    }
}
