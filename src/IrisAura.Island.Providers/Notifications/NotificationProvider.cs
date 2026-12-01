using IrisAura.Island.Activities;
using Serilog;

namespace IrisAura.Island.Providers.Notifications;

/// <summary>
/// Notifications from any app drop from the Island (BLUEPRINT §8.6.9; ADR 0015). Reads Windows' notification centre
/// through <see cref="INotificationSource"/>: on Windows' change event when it works, and every second otherwise
/// (diff by id). Notifications that were already there when it starts do not pop up; they are only in the drawer.
/// Content is held in memory only and never logged.
/// </summary>
public sealed class NotificationProvider : IActivityProvider
{
    public const string ProviderId = "notifications";

    /// <summary>Safety-net poll when Windows' change event works (it drives the updates; ADR 0015 measurements).</summary>
    public static readonly TimeSpan EventPollInterval = TimeSpan.FromSeconds(15);

    /// <summary>Poll when the change event is not available (each read costs CPU, so not every second).</summary>
    public static readonly TimeSpan FallbackPollInterval = TimeSpan.FromSeconds(3);

    private readonly Func<INotificationSource> _sourceFactory;
    private readonly object _gate = new();
    private readonly HashSet<uint> _known = [];
    private INotificationSource? _source;
    private IActivitySink? _sink;
    private Timer? _timer;
    private IReadOnlyList<NotificationItem> _current = [];
    private NotificationPrefs _prefs;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private bool _seeded;

    public NotificationProvider(Func<INotificationSource> sourceFactory, NotificationPrefs? prefs = null)
    {
        _sourceFactory = sourceFactory;
        _prefs = prefs ?? NotificationPrefs.Default;
    }

    /// <summary>The notification list changed (drawer). Raised on a worker thread.</summary>
    public event EventHandler? Changed;

    public string Id => ProviderId;

    public string DisplayName => "Notifications";

    /// <summary>Access as of the last start; <see cref="NotificationAccess.NoIdentity"/> before it.</summary>
    public NotificationAccess Access { get; private set; } = NotificationAccess.NoIdentity;

    /// <summary>Whether the provider is reading notifications now.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _sink is not null;
            }
        }
    }

    /// <summary>The notifications in Windows' notification centre, newest first, without blocked apps.</summary>
    public IReadOnlyList<NotificationItem> Current
    {
        get
        {
            lock (_gate)
            {
                return [.. _current.Where(n => !_prefs.IsBlocked(n.AppId)).OrderByDescending(n => n.Created)];
            }
        }
    }

    public NotificationPrefs Prefs
    {
        get
        {
            lock (_gate)
            {
                return _prefs;
            }
        }
    }

    /// <summary>Applies new preferences (Settings); takes effect for the next banner and the drawer at once.</summary>
    public void SetPrefs(NotificationPrefs prefs)
    {
        lock (_gate)
        {
            _prefs = prefs;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Start(IActivitySink sink)
    {
        var source = _sourceFactory();
        Access = source.Access;
        if (source.Access != NotificationAccess.Allowed)
        {
            source.Dispose();
            sink.ReportUnavailable(source.Access switch
            {
                NotificationAccess.NoIdentity => "Notifications are not turned on (Settings → Notifications)",
                NotificationAccess.Unsupported => "Notification access is not available on this Windows build",
                NotificationAccess.Denied => "Notification access is turned off in Windows privacy settings",
                _ => "Notification access has not been allowed yet (Settings → Notifications)",
            });
            return;
        }

        source.Changed += (_, _) => _ = PollAsync();
        var interval = source.HasChangeEvents ? EventPollInterval : FallbackPollInterval;
        lock (_gate)
        {
            _source = source;
            _sink = sink;
            _known.Clear();
            _current = [];
            _seeded = false;
            _timer = new Timer(_ => _ = PollAsync(fromTimer: true), null, TimeSpan.Zero, interval);
        }

        Log.Information("Notification provider started (change events {Events}, poll every {Seconds} s)", source.HasChangeEvents, interval.TotalSeconds);
    }

    public void Stop()
    {
        INotificationSource? source;
        lock (_gate)
        {
            source = _source;
            _source = null;
            _sink = null;
            _timer?.Dispose();
            _timer = null;
            _current = [];
            _known.Clear();
        }

        source?.Dispose();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool OnAction(string activityId, string actionId) => false; // the shell opens the app by its AUMID

    /// <summary>Removes one notification from Windows' notification centre (drawer).</summary>
    public void Remove(uint id)
    {
        INotificationSource? source;
        lock (_gate)
        {
            source = _source;
            _current = [.. _current.Where(n => n.Id != id)];
            _known.Remove(id);
        }

        source?.Remove(id);
        _sink?.End(ActivityIdFor(id));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Removes every notification shown in the drawer (blocked apps' notifications stay in Windows).</summary>
    public void ClearAll()
    {
        INotificationSource? source;
        List<NotificationItem> visible;
        bool nothingLeft;
        lock (_gate)
        {
            source = _source;
            visible = [.. _current.Where(n => !_prefs.IsBlocked(n.AppId))];
            _current = [.. _current.Where(n => _prefs.IsBlocked(n.AppId))];
            nothingLeft = _current.Count == 0;
            _known.ExceptWith(visible.Select(n => n.Id));
        }

        if (source is not null && visible.Count > 0)
        {
            if (nothingLeft)
            {
                source.Clear();
            }
            else
            {
                foreach (var n in visible)
                {
                    source.Remove(n.Id);
                }
            }
        }

        foreach (var n in visible)
        {
            _sink?.End(ActivityIdFor(n.Id));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Activity id of a notification banner.</summary>
    public static string ActivityIdFor(uint id) => $"n-{id}";

    /// <summary>The banner activity for one notification (§8.6.9: 380 × 72, 4 s, click opens the app).</summary>
    public static ActivitySpec BannerFor(NotificationItem item, bool hideContent)
    {
        var (title, text) = NotificationRules.Display(item, hideContent);
        return new ActivitySpec(
            ActivityIdFor(item.Id),
            ActivityKind.Notification,
            new CompactContent(LeadingText: item.AppName, TrailingText: title),
            new ExpandedContent(title, text),
            SourceAppId: item.AppId,
            AccessibleText: NotificationRules.Accessible(item, hideContent),
            View: new NotificationVisual(item, hideContent));
    }

    /// <summary>
    /// One poll: diff the notification centre against what is known, banner the new ones (test hook). Polls run one at a
    /// time; a change event or an explicit call waits for a running poll instead of being dropped, so no change is
    /// missed; only the safety timer skips when a poll is already running.
    /// </summary>
    internal async Task PollAsync(bool fromTimer = false)
    {
        if (fromTimer ? !await _pollGate.WaitAsync(0).ConfigureAwait(false) : !await _pollGate.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            INotificationSource? source;
            lock (_gate)
            {
                source = _source;
            }

            if (source is null)
            {
                return;
            }

            IReadOnlyList<NotificationItem> all;
            try
            {
                all = await source.GetAllAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Warning("Reading notifications failed ({Error})", ex.GetType().Name);
                return;
            }

            List<NotificationItem> banners = [];
            List<uint> gone = [];
            bool changed;
            IActivitySink? sink;
            NotificationPrefs prefs;
            lock (_gate)
            {
                if (_source is null)
                {
                    return; // stopped meanwhile
                }

                sink = _sink;
                prefs = _prefs;
                var added = NotificationRules.Added(_known, all);
                if (_seeded)
                {
                    banners.AddRange(NotificationRules.BannersFor(added, prefs));
                }

                gone.AddRange(_known.Except(all.Select(n => n.Id)));
                changed = !_seeded || !NotificationRules.SameIds(_current, all);
                _current = all;
                _known.Clear();
                _known.UnionWith(all.Select(n => n.Id));
                _seeded = true;
            }

            foreach (var id in gone)
            {
                sink?.End(ActivityIdFor(id)); // dismissed elsewhere: drop its banner too
            }

            foreach (var item in banners)
            {
                sink?.Start(BannerFor(item, prefs.HideContent));
            }

            if (changed)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _pollGate.Release();
        }
    }
}
