using System.Diagnostics;
using System.Management;
using NAudio.CoreAudioApi;
using Serilog;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using Windows.System.Power;

namespace IrisAura.Island.Providers.Controls;

/// <summary>
/// The state behind the quick controls (owner request 2026-12-01; ADR 0018). <see langword="null"/> means "not available
/// on this PC" (no Wi-Fi radio, external monitor without brightness, no hotspot-capable connection…).
/// </summary>
public sealed record QuickState(
    bool? WiFi,
    bool? Bluetooth,
    bool? Hotspot,
    bool? EnergySaver,
    double? Volume,
    bool Muted,
    int? Brightness)
{
    public static QuickState Unknown { get; } = new(null, null, null, null, null, false, null);
}

/// <summary>Reads and changes the quick-control settings (the real Windows one, or a fake in tests).</summary>
public interface IQuickControls
{
    Task<QuickState> ReadAsync();

    /// <summary>Turns the Wi-Fi or Bluetooth radio on or off; false when Windows refused.</summary>
    Task<bool> SetRadioAsync(bool wifi, bool on);

    /// <summary>Starts or stops the mobile hotspot; false when Windows refused.</summary>
    Task<bool> SetHotspotAsync(bool on);

    /// <summary>Default output volume, 0–1.</summary>
    void SetVolume(double level);

    void SetMuted(bool muted);

    /// <summary>Laptop panel brightness, 0–100; false when not supported.</summary>
    bool SetBrightness(int percent);

    /// <summary>Opens a Windows Settings page (<c>ms-settings:…</c>) or a Windows app from System32.</summary>
    void Open(string target);
}

/// <summary>
/// Windows implementation, documented APIs only (ADR 0018): <c>Windows.Devices.Radios.Radio</c> (Wi-Fi / Bluetooth
/// radio state), <c>NetworkOperatorTetheringManager</c> (mobile hotspot), <c>PowerManager.EnergySaverStatus</c> (read
/// only), CoreAudio endpoint volume (NAudio), WMI <c>WmiMonitorBrightness</c> / <c>WmiSetBrightness</c> (laptop
/// panels). Things Windows offers no API for (airplane mode, night light, energy saver on/off, cast, project …) open
/// their Settings page or Windows app instead; nothing is simulated with keystrokes.
/// </summary>
public sealed class WindowsQuickControls : IQuickControls
{
    private bool _radioAccessAsked;

    public async Task<QuickState> ReadAsync()
    {
        bool? wifi = null, bluetooth = null, hotspot = null, energySaver = null;
        try
        {
            foreach (var radio in await RadiosAsync().ConfigureAwait(false))
            {
                if (radio.Kind == RadioKind.WiFi)
                {
                    wifi = radio.State == RadioState.On;
                }
                else if (radio.Kind == RadioKind.Bluetooth)
                {
                    bluetooth = radio.State == RadioState.On;
                }
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Log.Information("Quick controls: radios unavailable ({Error})", ex.GetType().Name);
        }

        try
        {
            if (Tethering() is { } tethering)
            {
                hotspot = tethering.TetheringOperationalState == TetheringOperationalState.On;
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentException)
        {
            hotspot = null;
        }

        try
        {
            energySaver = PowerManager.EnergySaverStatus switch
            {
                EnergySaverStatus.On => true,
                EnergySaverStatus.Off => false,
                _ => null, // disabled: plugged in or not supported
            };
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TypeLoadException)
        {
            energySaver = null;
        }

        double? volume = null;
        var muted = false;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            volume = device.AudioEndpointVolume.MasterVolumeLevelScalar;
            muted = device.AudioEndpointVolume.Mute;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            volume = null; // no output device
        }

        return new QuickState(wifi, bluetooth, hotspot, energySaver, volume, muted, ReadBrightness());
    }

    public async Task<bool> SetRadioAsync(bool wifi, bool on)
    {
        try
        {
            var kind = wifi ? RadioKind.WiFi : RadioKind.Bluetooth;
            var radio = (await RadiosAsync().ConfigureAwait(false)).FirstOrDefault(r => r.Kind == kind);
            if (radio is null)
            {
                return false;
            }

            var result = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
            Log.Information("Quick controls: {Radio} radio {State} ({Result})", kind, on ? "on" : "off", result);
            return result == RadioAccessStatus.Allowed;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Log.Information("Quick controls: radio change failed ({Error})", ex.GetType().Name);
            return false;
        }
    }

    public async Task<bool> SetHotspotAsync(bool on)
    {
        try
        {
            if (Tethering() is not { } tethering)
            {
                return false;
            }

            var result = on ? await tethering.StartTetheringAsync() : await tethering.StopTetheringAsync();
            Log.Information("Quick controls: hotspot {State} ({Status})", on ? "on" : "off", result.Status);
            return result.Status == TetheringOperationStatus.Success;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Information("Quick controls: hotspot change failed ({Error})", ex.GetType().Name);
            return false;
        }
    }

    public void SetVolume(double level) => WithEndpoint(v => v.MasterVolumeLevelScalar = (float)Math.Clamp(level, 0, 1));

    public void SetMuted(bool muted) => WithEndpoint(v => v.Mute = muted);

    public bool SetBrightness(int percent)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            var any = false;
            foreach (ManagementObject method in searcher.Get())
            {
                using (method)
                {
                    method.InvokeMethod("WmiSetBrightness", [1u, (byte)Math.Clamp(percent, 0, 100)]);
                    any = true;
                }
            }

            return any;
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Open(string target)
    {
        try
        {
            var start = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), Path.GetFileName(target))) { UseShellExecute = true }
                : new ProcessStartInfo(target) { UseShellExecute = true };
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Information("Quick controls: could not open a Windows page ({Error})", ex.GetType().Name);
        }
    }

    private static int? ReadBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementObject item in searcher.Get())
            {
                using (item)
                {
                    return Convert.ToInt32(item["CurrentBrightness"], System.Globalization.CultureInfo.InvariantCulture);
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // external monitor or no WMI brightness
        }

        return null;
    }

    private static void WithEndpoint(Action<AudioEndpointVolume> change)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            change(device.AudioEndpointVolume);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Information("Quick controls: volume unavailable ({Error})", ex.GetType().Name);
        }
    }

    private static NetworkOperatorTetheringManager? Tethering() =>
        NetworkInformation.GetInternetConnectionProfile() is { } profile
            ? NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile)
            : null;

    private async Task<IReadOnlyList<Radio>> RadiosAsync()
    {
        if (!_radioAccessAsked)
        {
            _radioAccessAsked = true;
            await Radio.RequestAccessAsync();
        }

        return await Radio.GetRadiosAsync();
    }
}
