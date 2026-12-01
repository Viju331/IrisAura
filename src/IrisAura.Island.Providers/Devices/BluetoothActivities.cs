using IrisAura.Island.Activities;

namespace IrisAura.Island.Providers.Devices;

/// <summary>What kind of device connected; chooses the glyph. <see cref="Audio"/> is headphones.</summary>
public enum DeviceCategory
{
    Other,
    Audio,
    Mouse,
    Keyboard,
    Phone,
    Earbuds,
    Headset,
    Speaker,
    Gamepad,
    Watch,
}

/// <summary>How the device is connected (owner request 2026-12-01: "wired or Bluetooth").</summary>
public enum DeviceConnection
{
    Bluetooth,
    Wired,
    Usb,
}

/// <summary>View payload of the "connected" banner (Phase 4B device design): the Island draws the device glyph and a battery ring.</summary>
/// <param name="Name">Device name (shown, never logged).</param>
/// <param name="Category">Device kind.</param>
/// <param name="BatteryPercent">Battery level, or <see langword="null"/> when Windows does not report it.</param>
/// <param name="Connection">Bluetooth, wired (audio jack) or USB.</param>
public sealed record BluetoothDeviceInfo(string Name, DeviceCategory Category, int? BatteryPercent, DeviceConnection Connection = DeviceConnection.Bluetooth);

/// <summary>Bluetooth "connected" activity and device classification (BLUEPRINT §8.6.6). Pure, for tests.</summary>
public static class BluetoothActivities
{
    public const string ActivityId = "bluetooth";

    /// <summary>
    /// Windows' Bluetooth battery level device property, read from a device node in the same container
    /// (shown in Settings for some headsets). ⚠ VERIFY per device: many devices, including some earbuds, do not set it.
    /// </summary>
    public const string BatteryPropertyKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    /// <summary>Classic Bluetooth Class of Device (raw 24-bit value) → category (Bluetooth Assigned Numbers, Baseband).</summary>
    public static DeviceCategory FromClassOfDevice(uint raw)
    {
        var major = (raw >> 8) & 0x1F;
        var minor = (raw >> 2) & 0x3F;
        var minorPeripheral = (raw >> 6) & 0x3;
        var peripheralType = (raw >> 2) & 0xF;
        return major switch
        {
            0x04 => minor switch // Audio/Video
            {
                0x01 or 0x02 => DeviceCategory.Headset, // wearable headset, hands-free
                0x05 or 0x07 or 0x08 or 0x0A => DeviceCategory.Speaker, // loudspeaker, portable, car, HiFi audio
                _ => DeviceCategory.Audio, // headphones and the rest
            },
            0x02 => DeviceCategory.Phone,
            0x07 => minor == 0x01 ? DeviceCategory.Watch : DeviceCategory.Other, // wearable: wristwatch
            0x05 => minorPeripheral switch
            {
                0x1 or 0x3 => DeviceCategory.Keyboard, // keyboard, combo
                0x2 => DeviceCategory.Mouse, // pointing device
                _ => peripheralType is 0x1 or 0x2 ? DeviceCategory.Gamepad : DeviceCategory.Other, // joystick, gamepad
            },
            _ => DeviceCategory.Other,
        };
    }

    /// <summary>
    /// Earbuds are not a Bluetooth device class: most report "headset" or "headphones". A device of an audio kind whose
    /// name says buds or pods is shown as earbuds. The name is only compared in memory, never logged.
    /// </summary>
    public static DeviceCategory Refine(DeviceCategory category, string? name)
    {
        if (category is not (DeviceCategory.Audio or DeviceCategory.Headset) || string.IsNullOrWhiteSpace(name))
        {
            return category;
        }

        var n = name.ToUpperInvariant();
        string[] hints = ["BUDS", "PODS", "EARBUD", "TWS", "IN-EAR", "IN EAR", "EARPHONE"];
        return hints.Any(n.Contains) ? DeviceCategory.Earbuds : category;
    }

    /// <summary>Bluetooth LE GAP Appearance (raw 16-bit value) → category.</summary>
    public static DeviceCategory FromAppearance(ushort raw)
    {
        var category = raw >> 6;
        var sub = raw & 0x3F;
        return category switch
        {
            0x001 => DeviceCategory.Phone,
            0x003 => DeviceCategory.Watch,
            0x00F => sub switch
            {
                0x01 => DeviceCategory.Keyboard,
                0x02 => DeviceCategory.Mouse,
                0x03 or 0x04 => DeviceCategory.Gamepad, // joystick, gamepad
                _ => DeviceCategory.Other,
            },
            0x021 => DeviceCategory.Speaker, // audio sink: speaker, soundbar, speakerphone
            0x025 => sub switch // wearable audio device
            {
                0x01 => DeviceCategory.Earbuds,
                0x02 => DeviceCategory.Headset,
                _ => DeviceCategory.Audio, // headphones, neckband
            },
            _ => DeviceCategory.Other,
        };
    }

    public static string GlyphFor(DeviceCategory category) => category switch
    {
        DeviceCategory.Audio => "Aura.Glyph.Headphones",
        DeviceCategory.Earbuds => "Aura.Glyph.Earbuds",
        DeviceCategory.Headset => "Aura.Glyph.Headset",
        DeviceCategory.Speaker => "Aura.Glyph.Speaker",
        DeviceCategory.Gamepad => "Aura.Glyph.Gamepad",
        DeviceCategory.Watch => "Aura.Glyph.Watch",
        DeviceCategory.Mouse => "Aura.Glyph.Mouse",
        DeviceCategory.Keyboard => "Aura.Glyph.Keyboard",
        DeviceCategory.Phone => "Aura.Glyph.Phone",
        _ => "Aura.Glyph.Device",
    };

    /// <summary>"&lt;device name&gt; connected", with the battery level when Windows exposes it.</summary>
    /// <param name="name">Device name as set by the user in Windows (shown, never logged).</param>
    /// <param name="category">Device kind.</param>
    /// <param name="batteryPercent">Battery level, or <see langword="null"/> when not reported.</param>
    /// <param name="connection">Bluetooth, wired or USB.</param>
    /// <param name="activityId">Activity id (wired audio uses its own).</param>
    public static ActivitySpec Connected(string name, DeviceCategory category, int? batteryPercent,
        DeviceConnection connection = DeviceConnection.Bluetooth, string activityId = ActivityId)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Bluetooth device" : name.Trim();
        var battery = batteryPercent is { } b ? Math.Clamp(b, 0, 100) : (int?)null;
        var via = ConnectionText(connection);
        var subtitle = battery is { } p ? $"{via} · {p}% battery" : $"Connected · {via}";
        return new ActivitySpec(
            activityId,
            ActivityKind.Bluetooth,
            new CompactContent(
                LeadingGlyph: GlyphFor(category),
                LeadingText: name,
                TrailingText: battery is { } t ? $"{t}%" : "Connected",
                Tone: ActivityTone.Success),
            new ExpandedContent(name, subtitle),
            AccessibleText: battery is { } a ? $"{name} connected by {via}, battery {a} percent" : $"{name} connected by {via}",
            View: new BluetoothDeviceInfo(name, category, battery, connection));
    }

    /// <summary>Status activity id of a connected device (side island icon).</summary>
    public static string StatusId(string deviceKey) => $"bt:{deviceKey}";

    /// <summary>
    /// Side-island status icon of a connected device (owner request 2026-12-01): its kind's glyph and a battery ring
    /// when Windows reports the level. AirPods and other earbuds use IrisAura's own earbuds glyph (no third-party
    /// product artwork, CLAUDE.md).
    /// </summary>
    public static ActivitySpec Status(string deviceKey, string? name, DeviceCategory category, int? batteryPercent)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Bluetooth device" : name.Trim();
        var battery = batteryPercent is { } b ? Math.Clamp(b, 0, 100) : (int?)null;
        return new ActivitySpec(
            StatusId(deviceKey),
            ActivityKind.Status,
            new CompactContent(LeadingGlyph: GlyphFor(category), LeadingText: name, TrailingProgress: battery / 100.0),
            AccessibleText: battery is { } a ? $"{name} connected, battery {a} percent" : $"{name} connected");
    }

    public static string ConnectionText(DeviceConnection connection) => connection switch
    {
        DeviceConnection.Wired => "Wired",
        DeviceConnection.Usb => "USB",
        _ => "Bluetooth",
    };
}

/// <summary>
/// Suppresses duplicate "connected" reports: a device with both classic and LE endpoints (common for earbuds)
/// connects on both within seconds. Keyed by the device container id.
/// </summary>
public sealed class ConnectionDeduplicator(TimeSpan window)
{
    private readonly Dictionary<string, DateTimeOffset> _recent = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns <see langword="true"/> the first time a container connects within the window.</summary>
    public bool ShouldAnnounce(string containerId, DateTimeOffset now)
    {
        foreach (var stale in _recent.Where(kv => now - kv.Value > window).Select(kv => kv.Key).ToList())
        {
            _recent.Remove(stale);
        }

        if (_recent.ContainsKey(containerId))
        {
            return false;
        }

        _recent[containerId] = now;
        return true;
    }
}
