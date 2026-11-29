using IrisAura.Island.Engine;
using IrisAura.Island.Providers.Calls;

namespace IrisAura.Island.Settings;

/// <summary>
/// Text form of the call-app list in Settings → Calls (KI-031): one app per line, <c>Name: process1, process2</c>
/// (process names without ".exe"). Lines starting with '#' are comments. Built-in apps keep their Store package
/// prefixes when they appear by the same name.
/// </summary>
public static class CallAppList
{
    public const int MaxApps = 32;

    public static string Format(IReadOnlyList<CallApp> apps) =>
        string.Join(Environment.NewLine, apps.Select(a => $"{a.DisplayName}: {string.Join(", ", a.ProcessNames)}"));

    /// <summary>Parses the text; <paramref name="errors"/> lists the line numbers that were ignored and why.</summary>
    public static List<CallAppSetting> Parse(string text, out List<string> errors)
    {
        errors = [];
        var apps = new List<CallAppSetting>();
        var lines = text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                errors.Add($"Line {i + 1}: expected \"Name: process\"");
                continue;
            }

            var name = line[..colon].Trim();
            var processes = line[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p)
                .Where(p => p.Length > 0 && p.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) < 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (name.Length == 0 || processes.Count == 0)
            {
                errors.Add($"Line {i + 1}: needs a name and at least one process name");
                continue;
            }

            if (apps.Count == MaxApps)
            {
                errors.Add($"Line {i + 1}: more than {MaxApps} apps; ignored");
                continue;
            }

            apps.Add(new CallAppSetting(name, processes));
        }

        return apps;
    }

    /// <summary>The apps the call provider uses: the user's list, or the built-in list when none is saved.</summary>
    public static IReadOnlyList<CallApp> ToCallApps(IReadOnlyList<CallAppSetting>? settings) =>
        settings is null or { Count: 0 }
            ? CallApp.Defaults
            : [.. settings.Select(s => new CallApp(
                s.Name,
                s.Processes,
                CallApp.Defaults.FirstOrDefault(d => d.DisplayName.Equals(s.Name, StringComparison.OrdinalIgnoreCase))?.PackageFamilyPrefixes ?? []))];
}
