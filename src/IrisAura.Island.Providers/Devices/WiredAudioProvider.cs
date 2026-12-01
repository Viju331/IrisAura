using IrisAura.Island.Activities;
using NAudio.CoreAudioApi;
using Serilog;

namespace IrisAura.Island.Providers.Devices;

/// <summary>Pure rules for wired and USB headphones (owner request 2026-12-01; unit-tested).</summary>
public static class WiredAudioRules
{
    public const string ActivityId = "wired-audio";

    /// <summary>PKEY_Device_EnumeratorName of the endpoint's device: HDAUDIO (jack), USB, BTHENUM / BTHHFENUM / BTHLE (Bluetooth).</summary>
    public static readonly PropertyKey EnumeratorNameKey = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);

    /// <summary>
    /// What a newly active output endpoint is, from its form factor (EndpointFormFactor: 3 headphones, 5 headset) and its
    /// bus. Bluetooth endpoints return <see langword="null"/> (the Bluetooth provider announces those), as do speakers,
    /// displays and unknown endpoints.
    /// </summary>
    public static (DeviceCategory Category, DeviceConnection Connection)? Classify(int formFactor, string? enumerator, string? friendlyName)
    {
        var bus = (enumerator ?? string.Empty).ToUpperInvariant();
        var name = (friendlyName ?? string.Empty).ToUpperInvariant();
        if (bus.StartsWith("BTH", StringComparison.Ordinal) || name.Contains("BLUETOOTH", StringComparison.Ordinal)
            || name.Contains("HANDS-FREE", StringComparison.Ordinal))
        {
            return null;
        }

        var category = formFactor switch
        {
            3 => DeviceCategory.Audio, // headphones
            5 => DeviceCategory.Headset,
            _ => (DeviceCategory?)null,
        };
        if (category is null)
        {
            return null;
        }

        string[] earbudHints = ["EARPHONE", "IN-EAR", "IN EAR", "EARBUD"];
        if (category == DeviceCategory.Audio && earbudHints.Any(name.Contains))
        {
            category = DeviceCategory.Earbuds;
        }

        return (category.Value, bus == "USB" ? DeviceConnection.Usb : DeviceConnection.Wired);
    }

    /// <summary>The "connected" banner: the device kind as its name (endpoint names are driver text such as "Realtek").</summary>
    public static ActivitySpec Banner(DeviceCategory category, DeviceConnection connection) =>
        BluetoothActivities.Connected(
            category switch
            {
                DeviceCategory.Headset => "Headset",
                DeviceCategory.Earbuds => "Earphones",
                _ => "Headphones",
            },
            category,
            null,
            connection,
            ActivityId);
}

/// <summary>
/// Wired and USB headphones (owner request 2026-12-01: "earbuds/headphones, wire or Bluetooth"): a CoreAudio endpoint
/// notification (NAudio <c>MMDeviceNotificationClient</c>, documented IMMNotificationClient) when an output endpoint
/// becomes active — a plug in the jack, a USB headset — shows a "connected" banner with the device kind and
/// "Wired" / "USB". Bluetooth audio is left to the Bluetooth provider. Endpoints already active at start are not announced.
/// Names are never logged.
/// </summary>
public sealed class WiredAudioProvider : IActivityProvider
{
    public const string ProviderId = "wired-audio";
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(4);

    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _recent = new(StringComparer.OrdinalIgnoreCase);
    private IActivitySink? _sink;
    private MMDeviceEnumerator? _enumerator;
    private MMDeviceNotificationClient? _notifications;

    public string Id => ProviderId;

    public string DisplayName => "Wired headphones";

    public void Start(IActivitySink sink)
    {
        lock (_gate)
        {
            _sink = sink;
            _enumerator = new MMDeviceEnumerator();
            _notifications = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
            _notifications.DeviceStateChanged += OnStateChanged;
            _notifications.DeviceAdded += OnAdded;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _sink = null;
            if (_notifications is not null)
            {
                _notifications.DeviceStateChanged -= OnStateChanged;
                _notifications.DeviceAdded -= OnAdded;
                try
                {
                    _notifications.Dispose();
                }
                catch (Exception)
                {
                    // Audio service restarted: the registration is already gone.
                }
            }

            _notifications = null;
            _enumerator?.Dispose();
            _enumerator = null;
        }
    }

    public bool OnAction(string activityId, string actionId) => false;

    private void OnStateChanged(object? sender, DeviceStateChangedEventArgs e)
    {
        if (e.NewState == DeviceState.Active)
        {
            Queue(e.DeviceId);
        }
    }

    private void OnAdded(object? sender, DeviceNotificationEventArgs e) => Queue(e.DeviceId);

    // Notifications arrive on an audio worker thread; reading the device there can deadlock, so work is queued.
    private void Queue(string deviceId) => ThreadPool.QueueUserWorkItem(_ => Announce(deviceId));

    private void Announce(string deviceId)
    {
        try
        {
            IActivitySink? sink;
            MMDeviceEnumerator? enumerator;
            lock (_gate)
            {
                sink = _sink;
                enumerator = _enumerator;
                var now = DateTimeOffset.UtcNow;
                if (sink is null || enumerator is null || (_recent.TryGetValue(deviceId, out var last) && now - last < Debounce))
                {
                    return;
                }

                _recent[deviceId] = now;
            }

            using var device = enumerator.GetDevice(deviceId);
            if (device.DataFlow != DataFlow.Render || device.State != DeviceState.Active)
            {
                return;
            }

            var properties = device.Properties;
            var formFactor = properties.Contains(PropertyKeys.PKEY_AudioEndpoint_FormFactor)
                ? Convert.ToInt32(properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor].Value, System.Globalization.CultureInfo.InvariantCulture)
                : 10;
            var bus = properties.Contains(WiredAudioRules.EnumeratorNameKey) ? properties[WiredAudioRules.EnumeratorNameKey].Value as string : null;
            if (WiredAudioRules.Classify(formFactor, bus, device.FriendlyName) is { } kind)
            {
                sink.Start(WiredAudioRules.Banner(kind.Category, kind.Connection));
            }
        }
        catch (Exception ex)
        {
            Log.Information("Wired audio: endpoint details unavailable ({Error})", ex.GetType().Name);
        }
    }
}
