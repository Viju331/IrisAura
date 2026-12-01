using System.Windows;
using System.Windows.Media;
using IrisAura.Island.Engine;

namespace IrisAura.Island.Views;

/// <summary>How a side-island icon pulses: always (camera, microphone), a few times on arrival, or not at all.</summary>
public enum SidePulse
{
    None,
    Intro,
    Forever,
}

/// <summary>One slot in the side island: an icon, or "+N" for icons that did not fit.</summary>
public sealed class SideIconView : ObservableObject
{
    private SidePulse _pulse;

    public SideIconView(string key, string? glyph, Brush brush, string name, SidePulse pulse, string? moreText = null)
    {
        Key = key;
        Glyph = glyph;
        Brush = brush;
        Name = name;
        _pulse = pulse;
        MoreText = moreText;
    }

    public string Key { get; }

    public string? Glyph { get; }

    public Brush Brush { get; }

    public string Name { get; }

    public string? MoreText { get; }

    public bool IsMore => MoreText is not null;

    /// <summary>Spacing before every slot but the first.</summary>
    public Thickness Margin { get; set; }

    public SidePulse Pulse
    {
        get => _pulse;
        set => SetProperty(ref _pulse, value);
    }

    /// <summary>
    /// Updates <paramref name="current"/> to show <paramref name="icons"/>: keeps the views of icons still present (so a
    /// running pulse does not restart), adds new ones, removes the rest. <paramref name="brushFor"/> resolves brush keys.
    /// </summary>
    public static List<SideIconView> Merge(IReadOnlyList<SideIconView> current, IReadOnlyList<SideIcon> icons, bool reducedMotion, Func<string, Brush> brushFor)
    {
        var (shown, more) = SideIconBuilder.Fit(icons);
        var result = new List<SideIconView>(shown.Count + 1);
        foreach (var icon in shown)
        {
            var pulse = reducedMotion ? SidePulse.None : icon.PulseForever ? SidePulse.Forever : SidePulse.Intro;
            var existing = current.FirstOrDefault(v => v.Key == icon.Key && v.Glyph == icon.Glyph);
            if (existing is not null)
            {
                if (reducedMotion || icon.PulseForever)
                {
                    existing.Pulse = pulse;
                }

                result.Add(existing);
            }
            else
            {
                result.Add(new SideIconView(icon.Key, icon.Glyph, brushFor(icon.Brush), icon.Name, pulse));
            }
        }

        if (more > 0)
        {
            result.Add(current.FirstOrDefault(v => v.IsMore && v.MoreText == $"+{more}")
                ?? new SideIconView("more", null, brushFor("Aura.Mist"), $"{more} more", SidePulse.None, $"+{more}"));
        }

        for (var i = 0; i < result.Count; i++)
        {
            result[i].Margin = new Thickness(i == 0 ? 0 : Shell.IslandLayout.SideIconSpacing, 0, 0, 0);
        }

        return result;
    }
}
