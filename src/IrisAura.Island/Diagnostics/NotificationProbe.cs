using System.Diagnostics;
using System.IO;
using System.Text.Json;
using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Notifications;

namespace IrisAura.Island.Diagnostics;

/// <summary>
/// <c>IrisAura.Island.exe --notification-probe report.json [--request-access]</c> (ADR 0015 evidence): reports whether this
/// process has package identity, whether the identity package is registered, the notification access status, whether
/// Windows' change event can be subscribed, and how many notifications the listener returns and how long that takes.
/// It never records notification content, app names or ids.
/// </summary>
internal static class NotificationProbe
{
    public static async Task<int> RunAsync(string path, bool requestAccess, int watchSeconds = 0)
    {
        var report = new Dictionary<string, object?>
        {
            ["windowsBuild"] = Environment.OSVersion.Version.Build,
            ["packageShipped"] = IdentityPackage.IsShipped,
            ["packageRegistered"] = IdentityPackage.IsRegistered(),
            ["hasIdentity"] = IdentityPackage.HasIdentity,
        };

        try
        {
            if (requestAccess)
            {
                report["requestAccess"] = (await UserNotificationSource.RequestAccessAsync()).ToString();
            }

            using var source = new UserNotificationSource();
            report["access"] = source.Access.ToString();
            if (source.Access == NotificationAccess.Allowed)
            {
                var events = 0;
                source.Changed += (_, _) => Interlocked.Increment(ref events);
                report["changeEvent"] = source.HasChangeEvents;
                var timer = Stopwatch.StartNew();
                var items = await source.GetAllAsync(CancellationToken.None);
                report["readMs"] = Math.Round(timer.Elapsed.TotalMilliseconds, 1);
                report["notificationCount"] = items.Count;
                report["withAppIcon"] = items.Count(i => i.AppIcon is not null);
                report["withTitle"] = items.Count(i => !string.IsNullOrEmpty(i.Title));
                timer.Restart();
                var cpu = Process.GetCurrentProcess().TotalProcessorTime;
                for (var i = 0; i < 10; i++)
                {
                    await source.GetAllAsync(CancellationToken.None);
                }

                report["readMsAverageWarm"] = Math.Round(timer.Elapsed.TotalMilliseconds / 10, 1);
                report["cpuMsPerReadWarm"] = Math.Round((Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds / 10, 1);

                if (watchSeconds > 0)
                {
                    // Counts Windows' change events while someone sends a test notification.
                    var before = items.Count;
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(watchSeconds, 120)));
                    report["watchSeconds"] = watchSeconds;
                    report["changeEventsSeen"] = Volatile.Read(ref events);
                    report["notificationCountAfterWatch"] = (await source.GetAllAsync(CancellationToken.None)).Count;
                    report["notificationCountBeforeWatch"] = before;
                }
            }
        }
        catch (Exception ex)
        {
            report["error"] = ex.GetType().Name;
            report["errorAt"] = new StackTrace(ex).GetFrames().Take(4).Select(f => f.GetMethod()?.Name).ToArray(); // method names only
        }

        File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return report.ContainsKey("error") ? 1 : 0;
    }
}
