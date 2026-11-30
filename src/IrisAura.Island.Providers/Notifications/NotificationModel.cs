namespace IrisAura.Island.Providers.Notifications;

/// <summary>
/// One Windows notification as the Island sees it (BLUEPRINT §8.6.9). Held in memory only: never logged, never written
/// to disk, never sent anywhere (PRIVACY.md). <see cref="AppIcon"/> is the app's logo as encoded image bytes.
/// </summary>
public sealed record NotificationItem(
    uint Id,
    string AppId,
    string AppName,
    string? Title,
    string? Body,
    DateTimeOffset Created,
    byte[]? AppIcon = null);

/// <summary>Whether the Island may read notifications.</summary>
public enum NotificationAccess
{
    /// <summary>The Island has no package identity (sparse package not registered for this user).</summary>
    NoIdentity,

    /// <summary>The listener API is missing on this Windows build.</summary>
    Unsupported,

    /// <summary>Not asked yet.</summary>
    Unspecified,

    Allowed,

    /// <summary>The user said no, or turned it off in Windows privacy settings.</summary>
    Denied,
}

/// <summary>Reads, removes and clears the user's notifications (the Windows listener, or a fake in tests).</summary>
public interface INotificationSource : IDisposable
{
    NotificationAccess Access { get; }

    /// <summary>The current notifications in Windows' notification centre, oldest first.</summary>
    Task<IReadOnlyList<NotificationItem>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>Removes one notification from Windows' notification centre.</summary>
    void Remove(uint id);

    /// <summary>Whether <see cref="Changed"/> works (set once a handler is attached).</summary>
    bool HasChangeEvents { get; }

    /// <summary>Removes all notifications from Windows' notification centre.</summary>
    void Clear();

    /// <summary>
    /// Raised when Windows reports a change, if it does for this app (the event is ⚠ unreliable for desktop apps; the
    /// provider also polls).
    /// </summary>
    event EventHandler? Changed;
}

/// <summary>A source that never has access (self-test, tests): the provider reports itself unavailable.</summary>
public sealed class UnavailableNotificationSource(NotificationAccess access = NotificationAccess.NoIdentity) : INotificationSource
{
    public NotificationAccess Access { get; } = access;

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    public bool HasChangeEvents => false;

    public Task<IReadOnlyList<NotificationItem>> GetAllAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<NotificationItem>>([]);

    public void Remove(uint id)
    {
    }

    public void Clear()
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>What the user chose in Settings → Notifications.</summary>
/// <param name="HideContent">Show "New notification" instead of the title and text (§8.6.9 "Show app name only").</param>
/// <param name="BlockedApps">App ids (AUMIDs) whose notifications never show on the Island.</param>
public sealed record NotificationPrefs(bool HideContent, IReadOnlySet<string> BlockedApps)
{
    public static NotificationPrefs Default { get; } = new(false, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    public bool IsBlocked(string appId) => BlockedApps.Contains(appId);
}

/// <summary>Payload of a notification banner activity; the Island maps it to its notification view.</summary>
public sealed record NotificationVisual(NotificationItem Item, bool HideContent);

/// <summary>Pure helpers (unit-tested).</summary>
public static class NotificationRules
{
    /// <summary>Text shown instead of the content when the user hides it.</summary>
    public const string HiddenText = "New notification";

    /// <summary>
    /// Banners for one poll: only the newest (banners that arrive together would expire together behind it, ADR 0015);
    /// the others are in the drawer.
    /// </summary>
    public const int MaxBannersPerBurst = 1;

    /// <summary>Notifications in <paramref name="current"/> whose id is not in <paramref name="known"/>, oldest first.</summary>
    public static IReadOnlyList<NotificationItem> Added(IReadOnlySet<uint> known, IReadOnlyList<NotificationItem> current) =>
        [.. current.Where(n => !known.Contains(n.Id)).OrderBy(n => n.Created)];

    /// <summary>Whether two snapshots hold the same notifications (by id).</summary>
    public static bool SameIds(IReadOnlyList<NotificationItem> a, IReadOnlyList<NotificationItem> b) =>
        a.Count == b.Count && a.Select(n => n.Id).ToHashSet().SetEquals(b.Select(n => n.Id));

    /// <summary>
    /// Banners for newly arrived notifications: blocked apps removed, newest <see cref="MaxBannersPerBurst"/> kept,
    /// oldest first so the newest shows last.
    /// </summary>
    public static IReadOnlyList<NotificationItem> BannersFor(IReadOnlyList<NotificationItem> added, NotificationPrefs prefs) =>
        [.. added.Where(n => !prefs.IsBlocked(n.AppId)).OrderBy(n => n.Created).TakeLast(MaxBannersPerBurst)];

    /// <summary>Title and first line, or the hidden text (never empty).</summary>
    public static (string Title, string? Text) Display(NotificationItem item, bool hideContent)
    {
        if (hideContent)
        {
            return (HiddenText, null);
        }

        var title = string.IsNullOrWhiteSpace(item.Title) ? item.AppName : item.Title.Trim();
        var text = FirstLine(item.Body);
        return (title, text);
    }

    /// <summary>The first non-empty line of <paramref name="body"/>, or <see langword="null"/>.</summary>
    public static string? FirstLine(string? body) =>
        body?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    /// <summary>Screen-reader text; app name only when content is hidden.</summary>
    public static string Accessible(NotificationItem item, bool hideContent)
    {
        var (title, text) = Display(item, hideContent);
        return hideContent
            ? $"Notification from {item.AppName}"
            : string.Join(", ", new[] { $"Notification from {item.AppName}", title, text }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    /// <summary>"now", "5 min", "2 h", "3 d" relative to <paramref name="now"/>.</summary>
    public static string Age(DateTimeOffset created, DateTimeOffset now)
    {
        var age = now - created;
        return age.TotalMinutes < 1 ? "now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours} h"
            : $"{(int)age.TotalDays} d";
    }
}
