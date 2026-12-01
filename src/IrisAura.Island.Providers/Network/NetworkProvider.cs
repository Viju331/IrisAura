using IrisAura.Island.Activities;
using Serilog;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace IrisAura.Island.Providers.Network;

/// <summary>How this PC is online.</summary>
public enum NetworkKind
{
    None,
    WiFi,
    Ethernet,
    Cellular,
}

/// <summary>Snapshot of the connection (no network names, no addresses: nothing identifying is read or shown).</summary>
/// <param name="Kind">Wi-Fi, Ethernet, cellular or none.</param>
/// <param name="HasInternet">Windows reports internet access (otherwise local network only).</param>
/// <param name="SignalBars">Wi-Fi / cellular signal 0–5, when Windows reports it.</param>
/// <param name="HotspotOn">The Windows mobile hotspot is on.</param>
/// <param name="HotspotClients">Devices connected to the hotspot.</param>
public sealed record NetworkState(NetworkKind Kind, bool HasInternet, int? SignalBars, bool HotspotOn, int HotspotClients);

/// <summary>Pure rules (unit-tested): status icons for the side island.</summary>
public static class NetworkRules
{
    /// <summary>Safety poll (battery): Windows' network event covers changes; only the hotspot client count needs 5 s.</summary>
    public static TimeSpan PollInterval(bool hotspotOn) => TimeSpan.FromSeconds(hotspotOn ? 5 : 30);

    public const string NetworkId = "network";
    public const string HotspotId = "hotspot";

    /// <summary>IANA interface types: 6 Ethernet, 71 IEEE 802.11 (Wi-Fi), 243/244 mobile broadband.</summary>
    public static NetworkKind KindFor(bool isWlan, bool isWwan, uint ianaType) =>
        isWlan || ianaType == 71 ? NetworkKind.WiFi
        : isWwan || ianaType is 243 or 244 ? NetworkKind.Cellular
        : NetworkKind.Ethernet;

    /// <summary>The connection icon, or <see langword="null"/> when offline. No internet → alert tone.</summary>
    public static ActivitySpec? NetworkStatus(NetworkState state)
    {
        if (state.Kind == NetworkKind.None)
        {
            return null;
        }

        var (glyph, label) = state.Kind switch
        {
            NetworkKind.WiFi => ("Aura.Glyph.Wifi", "Wi-Fi"),
            NetworkKind.Cellular => ("Aura.Glyph.Wifi", "Mobile network"),
            _ => ("Aura.Glyph.Ethernet", "Ethernet"),
        };
        var text = state.HasInternet ? $"{label} connected" : $"{label} connected, no internet";
        if (state.SignalBars is { } bars && state.Kind != NetworkKind.Ethernet)
        {
            text += $", signal {bars} of 5";
        }

        return new ActivitySpec(
            NetworkId,
            ActivityKind.Status,
            new CompactContent(LeadingGlyph: glyph, LeadingText: label, Tone: state.HasInternet ? ActivityTone.Default : ActivityTone.Alert),
            AccessibleText: text);
    }

    /// <summary>The hotspot icon with the number of connected devices as a badge, or <see langword="null"/> when off.</summary>
    public static ActivitySpec? HotspotStatus(NetworkState state) => !state.HotspotOn
        ? null
        : new ActivitySpec(
            HotspotId,
            ActivityKind.Status,
            new CompactContent(
                LeadingGlyph: "Aura.Glyph.Hotspot",
                LeadingText: "Mobile hotspot",
                TrailingText: state.HotspotClients > 0 ? Math.Min(state.HotspotClients, 99).ToString(System.Globalization.CultureInfo.InvariantCulture) : null),
            AccessibleText: state.HotspotClients == 1 ? "Mobile hotspot on, 1 device connected" : $"Mobile hotspot on, {state.HotspotClients} devices connected");
}

/// <summary>
/// Wi-Fi / Ethernet and mobile hotspot status icons for the side island (owner request 2026-12-01). Uses documented
/// WinRT APIs only: <c>NetworkInformation</c> (internet connection profile, its adapter type, connectivity level, signal
/// bars; <c>NetworkStatusChanged</c>) and <c>NetworkOperatorTetheringManager</c> (hotspot on/off, client count; read
/// only — the Island never turns the hotspot on or off). Network names and addresses are not read. Updates on Windows'
/// network event, plus a check every 30 s, or every 5 s while the hotspot is on (its client count has no event).
/// </summary>
public sealed class NetworkProvider : IActivityProvider
{
    public const string ProviderId = "network";

    private readonly object _gate = new();
    private IActivitySink? _sink;
    private Timer? _timer;
    private NetworkState? _last;
    private int _busy;

    public string Id => ProviderId;

    public string DisplayName => "Wi-Fi, Ethernet and hotspot";

    public void Start(IActivitySink sink)
    {
        lock (_gate)
        {
            _sink = sink;
            _last = null;
            _timer = new Timer(_ => Evaluate(), null, TimeSpan.Zero, NetworkRules.PollInterval(hotspotOn: false));
        }

        NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
    }

    public void Stop()
    {
        NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
        lock (_gate)
        {
            _sink = null;
            _timer?.Dispose();
            _timer = null;
        }
    }

    public bool OnAction(string activityId, string actionId) => false;

    /// <summary>The current state (also used by the system probe).</summary>
    public static NetworkState Read()
    {
        var profile = NetworkInformation.GetInternetConnectionProfile();
        if (profile is null)
        {
            return new NetworkState(NetworkKind.None, false, null, false, 0);
        }

        var level = profile.GetNetworkConnectivityLevel();
        var kind = level == NetworkConnectivityLevel.None
            ? NetworkKind.None
            : NetworkRules.KindFor(profile.IsWlanConnectionProfile, profile.IsWwanConnectionProfile, profile.NetworkAdapter?.IanaInterfaceType ?? 0);
        int? bars = profile.GetSignalBars() is { } b ? b : null;

        var hotspotOn = false;
        var clients = 0;
        try
        {
            var tethering = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
            hotspotOn = tethering.TetheringOperationalState == TetheringOperationalState.On;
            clients = hotspotOn ? (int)tethering.ClientCount : 0;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentException)
        {
            // No hotspot capability on this connection or PC.
        }

        return new NetworkState(kind, level == NetworkConnectivityLevel.InternetAccess, bars, hotspotOn, clients);
    }

    private void OnNetworkStatusChanged(object sender) => ThreadPool.QueueUserWorkItem(_ => Evaluate());

    private void Evaluate()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            return;
        }

        try
        {
            var state = Read();
            IActivitySink? sink;
            lock (_gate)
            {
                sink = _sink;
                if (sink is null || state == _last)
                {
                    return;
                }

                if (_last?.HotspotOn != state.HotspotOn)
                {
                    var interval = NetworkRules.PollInterval(state.HotspotOn);
                    _timer?.Change(interval, interval);
                }

                _last = state;
            }

            Publish(sink, NetworkRules.NetworkId, NetworkRules.NetworkStatus(state));
            Publish(sink, NetworkRules.HotspotId, NetworkRules.HotspotStatus(state));
        }
        catch (Exception ex)
        {
            Log.Information("Network status unavailable ({Error})", ex.GetType().Name);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private static void Publish(IActivitySink sink, string id, ActivitySpec? spec)
    {
        if (spec is null)
        {
            sink.End(id);
        }
        else
        {
            sink.Start(spec);
        }
    }
}
