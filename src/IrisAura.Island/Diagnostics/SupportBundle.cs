using System.IO;
using System.IO.Compression;
using System.Text;

namespace IrisAura.Island.Diagnostics;

/// <summary>What goes into a support file.</summary>
/// <param name="LogsFolder">Island logs (no user content by design).</param>
/// <param name="CrashFolder">Local crash reports.</param>
/// <param name="SettingsFile">island-settings.json (switches and SDK app keys; no activity content).</param>
public sealed record SupportSources(string LogsFolder, string CrashFolder, string SettingsFile);

/// <summary>
/// A zip the user can attach to a support request (BLUEPRINT §10 Phase 9 "privacy-safe diagnostics"). Built only when
/// the user asks (Settings → "Create a support file…" or <c>--support-bundle FILE</c>) and saved where the user chooses;
/// IrisAura never sends it anywhere. Every text entry is redacted (<see cref="Redactor"/>). Left out on purpose: the
/// file tray list (paths of the user's files), the timer, activity content, Face data.
/// </summary>
public static class SupportBundle
{
    public const long MaxLogBytes = 2_000_000;

    public static void Create(string zipPath, SupportSources sources, Redactor redactor, string systemSummary)
    {
        var temp = zipPath + ".tmp";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            Add(zip, "README.txt", Readme);
            Add(zip, "system.txt", redactor.Redact(systemSummary));
            if (File.Exists(sources.SettingsFile))
            {
                Add(zip, "island-settings.json", redactor.Redact(ReadShared(sources.SettingsFile)));
            }

            AddFolder(zip, "logs", sources.LogsFolder, "*.log", redactor, newest: 7);
            AddFolder(zip, "crash", sources.CrashFolder, "crash-*.txt", redactor, newest: 10);
        }

        File.Move(temp, zipPath, overwrite: true);
    }

    /// <summary>Version, OS and display facts: no names, no paths outside the app.</summary>
    public static string DescribeSystem() => new StringBuilder()
        .AppendLine($"IrisAura Island {typeof(SupportBundle).Assembly.GetName().Version}")
        .AppendLine($"Installed: {AppContext.BaseDirectory.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)}")
        .AppendLine($"OS: {Environment.OSVersion.VersionString}, {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}")
        .AppendLine($"Runtime: .NET {Environment.Version}, process {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}")
        .AppendLine($"Culture: {System.Globalization.CultureInfo.CurrentUICulture.Name}")
        .AppendLine($"Monitors: {Interop.NativeMethods.GetSystemMetrics(Interop.NativeMethods.SM_CMONITORS)}; primary {System.Windows.SystemParameters.PrimaryScreenWidth:0}x{System.Windows.SystemParameters.PrimaryScreenHeight:0} DIPs")
        .AppendLine($"Created: {DateTimeOffset.Now:O}")
        .ToString();

    private const string Readme = """
        IrisAura Island support file

        Created at your request. IrisAura never uploads it; you decide whether to send it.
        Contents (personal identifiers such as your user name, PC name, profile folder and email addresses replaced):
          system.txt            app version, Windows version, display count
          island-settings.json  your Island settings (switches, call apps, blocked SDK apps)
          logs\                 the last 7 days of Island logs (no media titles, notification text or file names)
          crash\                local crash reports, if any
        Not included: the file tray list, timers, activity or notification content, IrisAura Face Lab data.
        """;

    private static void AddFolder(ZipArchive zip, string prefix, string folder, string pattern, Redactor redactor, int newest)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in new DirectoryInfo(folder).GetFiles(pattern).OrderByDescending(f => f.LastWriteTimeUtc).Take(newest))
        {
            var text = ReadShared(file.FullName);
            if (text.Length > MaxLogBytes)
            {
                text = "(truncated to the last 2 MB)\n" + text[^(int)MaxLogBytes..];
            }

            Add(zip, $"{prefix}/{file.Name}", redactor.Redact(text));
        }
    }

    /// <summary>Reads a file the Island may still be writing (the current log).</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
