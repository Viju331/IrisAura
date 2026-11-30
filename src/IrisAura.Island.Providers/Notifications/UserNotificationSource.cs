using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace IrisAura.Island.Providers.Notifications;

/// <summary>
/// Windows notifications through <c>UserNotificationListener</c> (BLUEPRINT §8.6.9). Needs package identity (the sparse
/// package, ADR 0015) and the user's permission (asked from Settings with <see cref="RequestAccessAsync"/>). Uses only
/// documented APIs. Content stays in memory.
/// </summary>
public sealed class UserNotificationSource : INotificationSource
{
    private readonly UserNotificationListener? _listener;
    private readonly ConcurrentDictionary<string, byte[]?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<uint, NotificationItem> _parsed = new();
    private bool _subscribed;

    public UserNotificationSource()
    {
        if (!HasPackageIdentity())
        {
            Access = NotificationAccess.NoIdentity;
            return;
        }

        try
        {
            _listener = UserNotificationListener.Current;
            Access = Map(_listener.GetAccessStatus());
        }
        catch (Exception ex) when (ex is COMException or TypeLoadException or UnauthorizedAccessException or InvalidCastException)
        {
            Access = NotificationAccess.Unsupported;
        }
    }

    public NotificationAccess Access { get; private set; }

    /// <summary>Windows accepted a subscription to its change event (then the provider polls only as a safety net).</summary>
    public bool HasChangeEvents => _subscribed;

    public event EventHandler? Changed
    {
        add
        {
            ChangedCore += value;
            TrySubscribe();
        }

        remove => ChangedCore -= value;
    }

    private event EventHandler? ChangedCore;

    /// <summary>Whether this process runs with package identity (the sparse package is registered and matched).</summary>
    public static bool HasPackageIdentity()
    {
        try
        {
            return Windows.ApplicationModel.Package.Current?.Id is not null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            return false; // "The process has no package identity" (0x80073D54)
        }
    }

    /// <summary>
    /// Asks Windows for access. Must run on the UI thread of the Island process (the one with package identity); Windows
    /// shows its own consent prompt the first time.
    /// </summary>
    public static async Task<NotificationAccess> RequestAccessAsync()
    {
        if (!HasPackageIdentity())
        {
            return NotificationAccess.NoIdentity;
        }

        try
        {
            return Map(await UserNotificationListener.Current.RequestAccessAsync());
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            return NotificationAccess.Unsupported;
        }
    }

    /// <summary>The current access status without asking.</summary>
    public static NotificationAccess CurrentAccess()
    {
        using var source = new UserNotificationSource();
        return source.Access;
    }

    public async Task<IReadOnlyList<NotificationItem>> GetAllAsync(CancellationToken cancellationToken)
    {
        if (_listener is null || Access != NotificationAccess.Allowed)
        {
            return [];
        }

        IReadOnlyList<UserNotification> raw;
        try
        {
            raw = await _listener.GetNotificationsAsync(NotificationKinds.Toast).AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            Access = NotificationAccess.Denied; // switched off in Windows privacy settings meanwhile
            return [];
        }

        // Parsing a notification (text, app info, logo) is the expensive part; each one is parsed once and kept only
        // while it is still in the notification centre.
        var items = new List<NotificationItem>(raw.Count);
        var present = new HashSet<uint>();
        foreach (var n in raw)
        {
            var id = n.Id;
            present.Add(id);
            if (_parsed.TryGetValue(id, out var known))
            {
                items.Add(known);
            }
            else if (await ToItemAsync(n).ConfigureAwait(false) is { } item)
            {
                _parsed[id] = item;
                items.Add(item);
            }
        }

        foreach (var gone in _parsed.Keys.Where(k => !present.Contains(k)).ToList())
        {
            _parsed.TryRemove(gone, out _);
        }

        return [.. items.OrderBy(i => i.Created)];
    }

    public void Remove(uint id)
    {
        try
        {
            _listener?.RemoveNotification(id);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or ArgumentException)
        {
            // already gone
        }
    }

    public void Clear()
    {
        try
        {
            _listener?.ClearNotifications();
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            // nothing to clear or access withdrawn
        }
    }

    public void Dispose()
    {
        if (_subscribed && _listener is not null)
        {
            try
            {
                _listener.NotificationChanged -= OnNotificationChanged;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
            }
        }

        ChangedCore = null;
        _parsed.Clear();
    }

    private static NotificationAccess Map(UserNotificationListenerAccessStatus status) => status switch
    {
        UserNotificationListenerAccessStatus.Allowed => NotificationAccess.Allowed,
        UserNotificationListenerAccessStatus.Denied => NotificationAccess.Denied,
        _ => NotificationAccess.Unspecified,
    };

    private void TrySubscribe()
    {
        if (_subscribed || _listener is null || Access != NotificationAccess.Allowed)
        {
            return;
        }

        try
        {
            // ⚠ VERIFY (BLUEPRINT §8.6.9): often "Element not found" outside UWP; the provider then relies on polling.
            _listener.NotificationChanged += OnNotificationChanged;
            _subscribed = true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            _subscribed = false;
        }
    }

    private void OnNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args) =>
        ChangedCore?.Invoke(this, EventArgs.Empty);

    private async Task<NotificationItem?> ToItemAsync(UserNotification n)
    {
        try
        {
            string appId = string.Empty, appName = "App";
            byte[]? icon = null;
            try
            {
                if (n.AppInfo is { } info)
                {
                    appId = info.AppUserModelId ?? string.Empty;
                    if (info.DisplayInfo is { } display)
                    {
                        appName = string.IsNullOrWhiteSpace(display.DisplayName) ? appName : display.DisplayName;
                        icon = await IconAsync(appId, display).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or NullReferenceException)
            {
                // Some desktop apps have no AppInfo; keep the generic name.
            }

            string? title = null, body = null;
            var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
            if (binding?.GetTextElements() is { } elements)
            {
                var texts = elements.Select(t => t?.Text).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!).ToList();
                title = texts.FirstOrDefault();
                body = texts.Count > 1 ? string.Join("\n", texts.Skip(1)) : null;
            }

            return new NotificationItem(n.Id, appId, appName, title, body, n.CreationTime, icon);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or NullReferenceException)
        {
            return null; // removed while reading, or a notification Windows describes only partly
        }
    }

    private async Task<byte[]?> IconAsync(string appId, Windows.ApplicationModel.AppDisplayInfo display)
    {
        if (appId.Length > 0 && _icons.TryGetValue(appId, out var cached))
        {
            return cached;
        }

        byte[]? bytes = null;
        try
        {
            if (display.GetLogo(new Windows.Foundation.Size(64, 64)) is not { } logo)
            {
                return null;
            }

            using var stream = await logo.OpenReadAsync();
            using var read = stream.AsStreamForRead();
            using var buffer = new MemoryStream();
            await read.CopyToAsync(buffer).ConfigureAwait(false);
            bytes = buffer.Length is > 0 and < 1_000_000 ? buffer.ToArray() : null;
        }
        catch (Exception ex) when (ex is COMException or IOException or ArgumentException or UnauthorizedAccessException or NullReferenceException)
        {
            bytes = null;
        }

        if (appId.Length > 0)
        {
            _icons[appId] = bytes;
        }

        return bytes;
    }
}
