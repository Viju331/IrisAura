using System.IO;
using System.Text;
using Serilog;

namespace IrisAura.Island.Diagnostics;

/// <summary>
/// Local crash reports (BLUEPRINT §10 Phase 9 "crash handling"): on an unhandled exception the Island writes a redacted
/// text report to <c>%LocalAppData%\IrisAura\crash\</c> (newest 10 kept) and the log. Nothing is uploaded (CLAUDE.md:
/// no crash uploads). The user can include the reports in a support file.
/// </summary>
public sealed class CrashReporter(string folder, Redactor redactor, int keep = 10)
{
    public static string DefaultFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IrisAura", "crash");

    public string Folder => folder;

    /// <summary>Writes a report and returns its path, or null if it could not be written (never throws).</summary>
    public string? Write(Exception exception, string source, DateTimeOffset now)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"crash-{now:yyyyMMdd-HHmmss-fff}.txt");
            File.WriteAllText(path, Format(exception, source, now), Encoding.UTF8);
            Prune();
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Crash report could not be written ({Error})", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>The report text: version, OS, source and the exception chain with stack traces, redacted.</summary>
    public string Format(Exception exception, string source, DateTimeOffset now)
    {
        var text = new StringBuilder()
            .AppendLine("IrisAura Island crash report (local only; never uploaded)")
            .AppendLine($"Time:    {now:O}")
            .AppendLine($"Version: {typeof(CrashReporter).Assembly.GetName().Version}")
            .AppendLine($"OS:      {Environment.OSVersion.VersionString} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})")
            .AppendLine($"Runtime: {Environment.Version}")
            .AppendLine($"Source:  {source}")
            .AppendLine();
        for (var e = exception; e is not null; e = e.InnerException)
        {
            text.AppendLine($"{e.GetType().FullName}: {e.Message}")
                .AppendLine(e.StackTrace ?? "(no stack trace)")
                .AppendLine();
        }

        return redactor.Redact(text.ToString());
    }

    private void Prune()
    {
        foreach (var old in new DirectoryInfo(folder).GetFiles("crash-*.txt").OrderByDescending(f => f.Name).Skip(keep))
        {
            old.Delete();
        }
    }
}
