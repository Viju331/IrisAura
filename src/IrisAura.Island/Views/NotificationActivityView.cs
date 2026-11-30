using System.Windows.Media;
using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Notifications;
using IrisAura.Island.Shell;

namespace IrisAura.Island.Views;

/// <summary>
/// A notification banner (BLUEPRINT §8.6.9; ADR 0015): the app's icon, its name, the title and the first line, on glass
/// tinted with the icon's dominant colour. With "Hide content" only the app name and "New notification" show.
/// </summary>
public sealed class NotificationActivityView : ObservableObject, IActivityViewModel, IAccentSource
{
    private NotificationVisual _visual;
    private byte[]? _iconBytes;
    private ImageSource? _icon;
    private Color? _accent;
    private Brush? _accentBrush;
    private string? _accessible;

    public NotificationActivityView(IslandActivity activity)
    {
        _visual = activity.View as NotificationVisual
            ?? new NotificationVisual(new NotificationItem(0, string.Empty, "App", null, null, DateTimeOffset.Now), false);
        _accessible = activity.AccessibleText;
        LoadIcon();
    }

    public string AppName => _visual.Item.AppName;

    public string Title => NotificationRules.Display(_visual.Item, _visual.HideContent).Title;

    public string? Text => NotificationRules.Display(_visual.Item, _visual.HideContent).Text;

    public bool HasText => !string.IsNullOrEmpty(Text);

    public ImageSource? Icon => _icon;

    public bool HasIcon => _icon is not null;

    /// <summary>First letter of the app name when it has no icon.</summary>
    public string Initial => AppName.Length > 0 ? AppName[..1].ToUpperInvariant() : "?";

    public Color? Accent => _accent;

    /// <summary>The icon colour for the icon's glow, or the brand blue.</summary>
    public Brush AccentBrush => _accentBrush ??= _accent is { } c
        ? Frozen(new SolidColorBrush(c))
        : (Brush?)System.Windows.Application.Current?.TryFindResource("Aura.Blue") ?? Brushes.SteelBlue;

    public string AccessibleDescription => _accessible ?? NotificationRules.Accessible(_visual.Item, _visual.HideContent);

    public ExpandedKind? ExpandedKind => null;

    public double ExpandedHeight => 0;

    public void SetVisible(bool visible)
    {
    }

    public void Apply(IslandActivity activity)
    {
        if (activity.View is NotificationVisual visual)
        {
            _visual = visual;
        }

        _accessible = activity.AccessibleText;
        LoadIcon();
        OnPropertyChanged(string.Empty);
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private void LoadIcon()
    {
        var bytes = _visual.Item.AppIcon;
        if (ReferenceEquals(bytes, _iconBytes) && (_icon is not null || bytes is null))
        {
            return;
        }

        _iconBytes = bytes;
        _icon = bytes is null ? null : AppVisualsResolver.Decode(bytes, 64);
        _accent = ImageTint.ColorFrom(bytes);
        _accentBrush = null;
    }
}
