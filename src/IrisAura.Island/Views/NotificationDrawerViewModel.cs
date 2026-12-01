using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using IrisAura.Island.Providers.Notifications;

namespace IrisAura.Island.Views;

/// <summary>One notification row in the drawer.</summary>
public sealed class NotificationRowView(uint id, string title, string? text, string age, RelayCommand open, RelayCommand dismiss)
{
    public uint Id { get; } = id;

    public string Title { get; } = title;

    public string? Text { get; } = text;

    public bool HasText => !string.IsNullOrEmpty(Text);

    public string Age { get; } = age;

    public RelayCommand Open { get; } = open;

    public RelayCommand Dismiss { get; } = dismiss;

    public string AccessibleName => string.IsNullOrEmpty(Text) ? Title : $"{Title}, {Text}";
}

/// <summary>An app's notifications in the drawer, tinted with its icon's colour.</summary>
public sealed class NotificationGroupView(string appName, ImageSource? icon, Brush accent, IReadOnlyList<NotificationRowView> rows, RelayCommand clear)
{
    public string AppName { get; } = appName;

    public ImageSource? Icon { get; } = icon;

    public bool HasIcon => Icon is not null;

    public string Initial => AppName.Length > 0 ? AppName[..1].ToUpperInvariant() : "?";

    public Brush AccentBrush { get; } = accent;

    public IReadOnlyList<NotificationRowView> Rows { get; } = rows;

    public string CountText => Rows.Count == 1 ? "1" : Rows.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public RelayCommand Clear { get; } = clear;
}

/// <summary>
/// The notification drawer's content (ADR 0015): notifications grouped by app, newest group first, each app's newest
/// notification first. Content lives only in memory; icons and their tints are cached per app for the session.
/// </summary>
public sealed class NotificationDrawerViewModel : ObservableObject
{
    private readonly Dictionary<string, (ImageSource? Icon, Brush Accent)> _visuals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<NotificationItem> _open;
    private readonly Action<uint> _dismiss;
    private readonly Action<IReadOnlyList<uint>> _dismissMany;
    private string _statusText = string.Empty;
    private bool _isAvailable;

    public NotificationDrawerViewModel(Action<NotificationItem> open, Action<uint> dismiss, Action<IReadOnlyList<uint>> dismissMany)
    {
        _open = open;
        _dismiss = dismiss;
        _dismissMany = dismissMany;
    }

    public ObservableCollection<NotificationGroupView> Groups { get; } = [];

    /// <summary>Quick controls above the notifications (ADR 0018), or <see langword="null"/> without them.</summary>
    public QuickControlsViewModel? Controls { get; init; }

    public bool IsAvailable
    {
        get => _isAvailable;
        private set
        {
            if (SetProperty(ref _isAvailable, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Notifications can be read but there are none.</summary>
    public bool IsEmpty => IsAvailable && Groups.Count == 0;

    public bool HasAny => Groups.Count > 0;

    /// <summary>Why the drawer cannot show notifications (when <see cref="IsAvailable"/> is false).</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string Summary => Groups.Sum(g => g.Rows.Count) switch
    {
        0 => "Nothing new",
        1 => "1 notification",
        var n => $"{n} notifications",
    };

    /// <summary>Groups notifications by app (pure; unit-tested).</summary>
    public static IReadOnlyList<(string AppId, string AppName, IReadOnlyList<NotificationItem> Items)> Group(IReadOnlyList<NotificationItem> items) =>
        [.. items
            .GroupBy(n => n.AppId.Length > 0 ? n.AppId : n.AppName, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.First().AppName, (IReadOnlyList<NotificationItem>)[.. g.OrderByDescending(n => n.Created)]))
            .OrderByDescending(g => g.Item3[0].Created)];

    /// <summary>Rebuilds the drawer from the provider's list (UI thread).</summary>
    public void Update(IReadOnlyList<NotificationItem> items, NotificationPrefs prefs, NotificationAccess access, bool running, DateTimeOffset now)
    {
        IsAvailable = running;
        StatusText = running ? string.Empty : access switch
        {
            NotificationAccess.NoIdentity => "Notifications are not turned on for the Island yet.",
            NotificationAccess.Denied => "Windows does not allow the Island to read notifications. Allow it in Settings → Notifications.",
            NotificationAccess.Unsupported => "This version of Windows does not let apps read notifications.",
            NotificationAccess.Unspecified => "The Island needs your permission to read notifications.",
            _ => "Notifications are switched off on the Island.",
        };

        Groups.Clear();
        foreach (var (appId, appName, group) in Group(items))
        {
            var (icon, accent) = VisualsFor(appId, group[0].AppIcon);
            var rows = group.Select(n =>
            {
                var (title, text) = NotificationRules.Display(n, prefs.HideContent);
                return new NotificationRowView(n.Id, title, text, NotificationRules.Age(n.Created, now),
                    new RelayCommand(() => _open(n)), new RelayCommand(() => _dismiss(n.Id)));
            }).ToList();
            var ids = group.Select(n => n.Id).ToList();
            Groups.Add(new NotificationGroupView(appName, icon, accent, rows, new RelayCommand(() => _dismissMany(ids))));
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasAny));
        OnPropertyChanged(nameof(Summary));
    }

    private (ImageSource? Icon, Brush Accent) VisualsFor(string appId, byte[]? iconBytes)
    {
        if (_visuals.TryGetValue(appId, out var cached))
        {
            return cached;
        }

        var icon = iconBytes is null ? null : AppVisualsResolver.Decode(iconBytes, 64);
        var accent = ImageTint.BrushFrom(iconBytes)
            ?? (Brush?)Application.Current?.TryFindResource("Aura.Blue") ?? Brushes.SteelBlue;
        var visuals = (icon, accent);
        if (iconBytes is not null)
        {
            _visuals[appId] = visuals; // apps without an icon may get one later
        }

        return visuals;
    }
}
