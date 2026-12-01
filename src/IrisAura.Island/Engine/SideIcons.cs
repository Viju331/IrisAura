namespace IrisAura.Island.Engine;

/// <summary>
/// One icon in the side island (owner request 2026-12-01): a glyph resource key, a brand brush key and a name for
/// screen readers. <see cref="PulseForever"/> icons (camera, microphone in use) pulse for as long as they show; the
/// others pulse a few times when they appear.
/// </summary>
public sealed record SideIcon(string Key, string Glyph, string Brush, string Name, bool PulseForever);

/// <summary>
/// Builds the side island's icons from the arranged layout (pure; unit-tested): camera in use first (Aura.Cyan), then
/// microphone in use (Aura.Violet), then one icon per running activity in display order (main, bubble, queue), coloured
/// by its tone. Brand colours only (BLUEPRINT §0.4): no green/orange privacy dots of other platforms.
/// </summary>
public static class SideIconBuilder
{
    public const string CameraGlyph = "Aura.Glyph.Camera";
    public const string MicGlyph = "Aura.Glyph.Mic";

    public static IReadOnlyList<SideIcon> Build(ActivityLayout layout, bool islandCameraInUse = false)
    {
        var icons = new List<SideIcon>();
        var camera = islandCameraInUse || layout.PrivacyIndicators.Any(a => a.Compact.LeadingGlyph == CameraGlyph);
        var mic = layout.PrivacyIndicators.Any(a => a.Compact.LeadingGlyph == MicGlyph);
        if (camera)
        {
            icons.Add(new SideIcon("privacy:camera", CameraGlyph, "Aura.Cyan", "Camera in use", PulseForever: true));
        }

        if (mic)
        {
            icons.Add(new SideIcon("privacy:mic", MicGlyph, "Aura.Violet", "Microphone in use", PulseForever: true));
        }

        foreach (var activity in layout.PersistentInOrder)
        {
            icons.Add(new SideIcon(
                activity.Id,
                GlyphFor(activity),
                activity.Compact.Tone switch
                {
                    Activities.ActivityTone.Success => "Aura.Cyan",
                    Activities.ActivityTone.Alert => "Aura.Error",
                    _ => "Aura.Frost",
                },
                activity.AccessibleText ?? activity.Compact.LeadingText ?? activity.Kind.ToString(),
                PulseForever: false));
        }

        return icons;
    }

    /// <summary>The activity's own glyph, or one for its kind.</summary>
    public static string GlyphFor(IslandActivity activity) => activity.Compact.LeadingGlyph ?? activity.Kind switch
    {
        Activities.ActivityKind.Media => "Aura.Glyph.Play",
        Activities.ActivityKind.Timer => "Aura.Glyph.Timer",
        Activities.ActivityKind.Download => "Aura.Glyph.Download",
        Activities.ActivityKind.Call => "Aura.Glyph.Call",
        Activities.ActivityKind.Charging => "Aura.Glyph.Bolt",
        Activities.ActivityKind.Bluetooth => "Aura.Glyph.Device",
        Activities.ActivityKind.Notification => "Aura.Glyph.Bell",
        Activities.ActivityKind.Face => "Aura.Glyph.FaceBrackets",
        _ => "Aura.Glyph.Device",
    };

    /// <summary>Icons that fit (<see cref="Shell.IslandLayout.SideMaxIcons"/>) and how many are left over ("+N").</summary>
    public static (IReadOnlyList<SideIcon> Shown, int More) Fit(IReadOnlyList<SideIcon> icons)
    {
        var max = Shell.IslandLayout.SideMaxIcons;
        return icons.Count <= max ? (icons, 0) : ([.. icons.Take(max - 1)], icons.Count - (max - 1));
    }
}
