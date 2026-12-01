using System.IO;
using System.Text.Json;
using Serilog;

namespace IrisAura.Island.Engine;

/// <summary>A call app the user added or changed (Settings → Calls): display name and process names.</summary>
public sealed record CallAppSetting(string Name, List<string> Processes);

/// <summary>An app whose notifications the user blocked (Settings → Notifications): its AUMID and display name.</summary>
public sealed record NotificationAppSetting(string Id, string Name);

/// <summary>
/// User settings for the Island (BLUEPRINT §8.7), edited in the settings window. Never stores activity or
/// notification content. Values outside their range are clamped when applied (<see cref="Normalized"/>).
/// </summary>
public sealed record IslandSettings
{
    public const int MinHoverDelayMs = 100;
    public const int MaxHoverDelayMs = 500;

    /// <summary>"Primary" or "FollowCursor".</summary>
    public string Monitor { get; init; } = "Primary";

    /// <summary>Show over full-screen apps (off: the Island hides over full-screen video and games).</summary>
    public bool ShowOverFullscreen { get; init; }

    /// <summary>Hover delay before the panel opens, 100–500 ms.</summary>
    public int HoverDelayMs { get; init; } = 150;

    /// <summary>"FollowWindows", "On" or "Off".</summary>
    public string ReducedMotion { get; init; } = "FollowWindows";

    /// <summary>With nothing to show, shrink the pill to a 4 px lip until the cursor reaches it (KI-015).</summary>
    public bool AutoHideWhenIdle { get; init; }

    /// <summary>Hide an activity while its own app is in front (owner request 2026-11-25).</summary>
    public bool HideWhenSourceAppInFront { get; init; } = true;

    /// <summary>Glass look: translucent pill tinted with the activity's colour (ADR 0015); off = the solid black pill.</summary>
    public bool GlassAppearance { get; init; } = true;

    /// <summary>
    /// Side island (owner request 2026-12-01): camera / microphone in use and every running activity's icon in a small
    /// island to the right of the main one; the main island keeps the text.
    /// </summary>
    public bool SideIsland { get; init; } = true;

    /// <summary>Resting the pointer at the right edge of the screen opens the notification panel (owner request 2026-12-01).</summary>
    public bool NotificationEdge { get; init; } = true;

    /// <summary>Calendar card in the panel (off by default since 2026-12-01).</summary>
    public bool PanelCalendar { get; init; }

    /// <summary>Camera mirror card in the panel (off by default since 2026-12-01).</summary>
    public bool PanelCameraMirror { get; init; }

    /// <summary>Notifications on the Island show "New notification" instead of their title and text.</summary>
    public bool NotificationsHideContent { get; init; }

    /// <summary>
    /// Keep showing notification banners while Windows' Do not disturb is on, so Do not disturb can hide Windows' own
    /// pop-ups while the Island still shows them (ADR 0015). Island quiet mode still hides them.
    /// </summary>
    public bool NotificationsDuringWindowsQuiet { get; init; }

    /// <summary>Apps whose notifications never show on the Island.</summary>
    public List<NotificationAppSetting> NotificationsBlockedApps { get; init; } = [];

    /// <summary>Call apps; <see langword="null"/> = the built-in list.</summary>
    public List<CallAppSetting>? CallApps { get; init; }

    /// <summary>Settings with every value inside its allowed range.</summary>
    public IslandSettings Normalized() => this with
    {
        Monitor = Monitor is "FollowCursor" ? "FollowCursor" : "Primary",
        HoverDelayMs = Math.Clamp(HoverDelayMs, MinHoverDelayMs, MaxHoverDelayMs),
        ReducedMotion = ReducedMotion is "On" or "Off" ? ReducedMotion : "FollowWindows",
        CallApps = CallApps?.Where(a => !string.IsNullOrWhiteSpace(a.Name) && a.Processes is { Count: > 0 })
            .Select(a => a with { Name = a.Name.Trim(), Processes = [.. a.Processes.Select(p => p.Trim()).Where(p => p.Length > 0)] })
            .Where(a => a.Processes.Count > 0)
            .Take(32)
            .ToList(),
        NotificationsBlockedApps = [.. (NotificationsBlockedApps ?? [])
            .Where(a => !string.IsNullOrWhiteSpace(a.Id))
            .DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
            .Take(200)],
    };

    /// <summary>Provider id → enabled. Providers not listed use their default.</summary>
    public Dictionary<string, bool> Providers { get; init; } = new(StringComparer.Ordinal);

    /// <summary>SDK apps the user blocked (exe path + app name keys; §8.7 "SDK: block an app").</summary>
    public List<string> SdkBlockedApps { get; init; } = [];

    /// <summary>Camera mirror in the panel (§8.13A): off until the user turns it on.</summary>
    public bool CameraMirror { get; init; }

    public bool IsEnabled(string providerId, bool defaultValue) =>
        Providers.TryGetValue(providerId, out var enabled) ? enabled : defaultValue;

    public IslandSettings WithProvider(string providerId, bool enabled)
    {
        var providers = new Dictionary<string, bool>(Providers, StringComparer.Ordinal) { [providerId] = enabled };
        return this with { Providers = providers };
    }
}

/// <summary>
/// Persists <see cref="IslandSettings"/> as JSON in <c>%LocalAppData%\IrisAura\island-settings.json</c>.
/// Atomic writes; a missing or corrupt file yields defaults.
/// </summary>
public sealed class IslandSettingsStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IrisAura", "island-settings.json");

    public string FilePath => path;

    public IslandSettings Load()
    {
        try
        {
            if (!File.Exists(path))
            {
                return new IslandSettings();
            }

            var loaded = JsonSerializer.Deserialize<IslandSettings>(File.ReadAllText(path), JsonOptions);
            return loaded is null
                ? new IslandSettings()
                : (loaded with
                {
                    Providers = new Dictionary<string, bool>(loaded.Providers ?? [], StringComparer.Ordinal),
                    SdkBlockedApps = loaded.SdkBlockedApps ?? [],
                    Monitor = loaded.Monitor ?? "Primary",
                    ReducedMotion = loaded.ReducedMotion ?? "FollowWindows",
                }).Normalized();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning("Island settings file unreadable ({Error}); using defaults", ex.GetType().Name);
            return new IslandSettings();
        }
    }

    public void Save(IslandSettings settings)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Island settings could not be saved ({Error})", ex.GetType().Name);
        }
    }
}
