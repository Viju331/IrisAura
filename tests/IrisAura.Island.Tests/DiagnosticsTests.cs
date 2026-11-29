using System.IO;
using System.IO.Compression;
using FluentAssertions;
using IrisAura.Island.Diagnostics;

namespace IrisAura.Island.Tests;

/// <summary>Phase 9 privacy-safe diagnostics: redaction, local crash reports, support files.</summary>
public sealed class DiagnosticsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("irisaura-diag-").FullName;
    private readonly Redactor _redactor = new(@"C:\Users\Asha Rao", "asha", "ASHA-LAPTOP");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Redactor_removes_profile_user_machine_sid_and_email()
    {
        var text = _redactor.Redact(
            @"Failed to open C:\Users\Asha Rao\Music\x.mp3 (c:/users/asha rao/AppData) for ASHA on asha-laptop, " +
            "sid S-1-5-21-1004336348-1177238915-682003330-1001, contact asha.rao@example.com; Pasha and dashas stay.");

        text.Should().NotContainAny("Asha Rao", "asha rao", "ASHA-LAPTOP", "asha-laptop", "S-1-5-21-1004336348", "example.com");
        text.Should().Contain(@"%USERPROFILE%\Music").And.Contain("<user>").And.Contain("<machine>").And.Contain("<sid>").And.Contain("<email>");
        text.Should().Contain("Pasha").And.Contain("dashas", "only whole words are replaced");
    }

    [Fact]
    public void Crash_reports_are_redacted_chained_and_pruned()
    {
        var reporter = new CrashReporter(Path.Combine(_dir, "crash"), _redactor, keep: 3);
        var exception = Throw(new InvalidOperationException(@"outer at C:\Users\Asha Rao\x", new IOException("inner for asha")));

        var first = reporter.Write(exception, "UI thread", DateTimeOffset.Parse("2026-11-29T10:00:00Z"));
        var text = File.ReadAllText(first!);
        text.Should().Contain("System.InvalidOperationException").And.Contain("System.IO.IOException").And.Contain("UI thread");
        text.Should().Contain(nameof(Throw), "the stack trace is kept").And.NotContain("Asha Rao").And.NotContain("for asha");

        for (var i = 1; i <= 4; i++)
        {
            reporter.Write(exception, "test", DateTimeOffset.Parse("2026-11-29T10:00:00Z").AddMinutes(i));
        }

        Directory.GetFiles(reporter.Folder, "crash-*.txt").Should().HaveCount(3, "only the newest reports are kept");
    }

    [Fact]
    public void Support_bundle_holds_redacted_logs_crashes_settings_and_nothing_else()
    {
        var logs = Directory.CreateDirectory(Path.Combine(_dir, "logs")).FullName;
        var crash = Directory.CreateDirectory(Path.Combine(_dir, "crash")).FullName;
        File.WriteAllText(Path.Combine(logs, "island-20261129.log"), @"provider media started for asha in C:\Users\Asha Rao");
        File.WriteAllText(Path.Combine(logs, "other.txt"), "not a log");
        File.WriteAllText(Path.Combine(crash, "crash-20261129-100000-000.txt"), "boom on ASHA-LAPTOP");
        var settings = Path.Combine(_dir, "island-settings.json");
        File.WriteAllText(settings, """{ "SdkBlockedApps": ["C:\\Users\\Asha Rao\\tool.exe|Tool"] }""");
        File.WriteAllText(Path.Combine(_dir, "island-shelf.json"), "user file list");

        var zip = Path.Combine(_dir, "support.zip");
        using (var holder = new FileStream(Path.Combine(logs, "island-20261129.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            // The current log is open for writing by the Island: the bundle must still read it.
            SupportBundle.Create(zip, new SupportSources(logs, crash, settings), _redactor, "OS on ASHA-LAPTOP");
        }

        using var archive = ZipFile.OpenRead(zip);
        archive.Entries.Select(e => e.FullName).Should().BeEquivalentTo(
            "README.txt", "system.txt", "island-settings.json", "logs/island-20261129.log", "crash/crash-20261129-100000-000.txt");
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            reader.ReadToEnd().Should().NotContainAny("Asha Rao", "ASHA-LAPTOP", " asha ");
        }

        File.Exists(zip + ".tmp").Should().BeFalse();
    }

    private static Exception Throw(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }
}
