using System.IO;
using FluentAssertions;
using IrisAura.Island.Engine;

namespace IrisAura.Island.Tests;

/// <summary>Uninstall cleanup of the Island's per-user files (ADR 0016): Island files go, Face Lab data stays.</summary>
public sealed class UserDataTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"irisaura-userdata-{Guid.NewGuid():N}");

    public UserDataTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Removes_island_files_logs_and_crash_reports_but_never_face_lab_data()
    {
        string[] island =
        [
            "island-settings.json", "island-settings.json.tmp", "island-state.json", "island-timer.json", "island-shelf.json",
            @"logs\island-20261130.log", @"logs\island-20261201.log", @"crash\crash-20261130-101010-123.txt",
        ];
        string[] kept =
        [
            @"Face\templates.bin", @"FaceLab\consent.json", @"logs\facelab-20261130.log", "notes-from-the-user.txt",
        ];
        foreach (var file in island.Concat(kept))
        {
            Write(file);
        }

        var result = IslandUserData.Remove(_root);

        island.Should().OnlyContain(f => !File.Exists(Path.Combine(_root, f)));
        kept.Should().OnlyContain(f => File.Exists(Path.Combine(_root, f)));
        Directory.Exists(Path.Combine(_root, "crash")).Should().BeFalse("the crash folder held only Island reports");
        Directory.Exists(Path.Combine(_root, "logs")).Should().BeTrue("another app's log is still in it");
        result.Failed.Should().Be(0);
        result.RootRemoved.Should().BeFalse();
    }

    [Fact]
    public void Removes_the_irisaura_folder_when_only_island_data_was_in_it()
    {
        Write("island-settings.json");
        Write(@"logs\island-20261130.log");
        Write(@"crash\crash-20261130-101010-123.txt");

        var result = IslandUserData.Remove(_root);

        Directory.Exists(_root).Should().BeFalse();
        result.RootRemoved.Should().BeTrue();
        result.Removed.Should().Be(6, "3 files + logs, crash and the IrisAura folder");
    }

    [Fact]
    public void A_file_in_use_is_reported_and_the_rest_is_still_removed()
    {
        Write("island-settings.json");
        Write(@"logs\island-20261130.log");
        using (File.Open(Path.Combine(_root, @"logs\island-20261130.log"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = IslandUserData.Remove(_root);

            result.Failed.Should().BeGreaterThan(0);
            File.Exists(Path.Combine(_root, "island-settings.json")).Should().BeFalse();
        }
    }

    [Fact]
    public void A_missing_folder_is_nothing_to_do() =>
        IslandUserData.Remove(Path.Combine(_root, "absent")).Should().Be(new UserDataRemoval(0, 0, false));

    private void Write(string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }
}
