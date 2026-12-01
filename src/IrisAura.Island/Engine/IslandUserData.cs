using System.IO;

namespace IrisAura.Island.Engine;

/// <summary>What <see cref="IslandUserData.Remove"/> did.</summary>
/// <param name="Removed">Files and folders deleted.</param>
/// <param name="Failed">Files that could not be deleted (in use, no access).</param>
/// <param name="RootRemoved">The IrisAura folder itself was removed because nothing else was left in it.</param>
public sealed record UserDataRemoval(int Removed, int Failed, bool RootRemoved);

/// <summary>
/// The Island's per-user files in <c>%LocalAppData%\IrisAura</c> (ADR 0016), removed on a full uninstall for the
/// uninstalling user: settings, quiet mode / hide-until, timer, file tray list (<c>island-*.json</c> and their temporary
/// files), Island logs (<c>logs\island-*.log</c>) and crash reports (<c>crash\crash-*.txt</c>). Everything else in the
/// folder is left alone — in particular IrisAura Face Lab's <c>Face</c> and <c>FaceLab</c> folders (encrypted templates,
/// consent), which are not the Island's to delete. The IrisAura folder is removed only when it is empty afterwards.
/// </summary>
public static class IslandUserData
{
    public static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IrisAura");

    public static UserDataRemoval Remove(string root)
    {
        if (!Directory.Exists(root))
        {
            return new UserDataRemoval(0, 0, false);
        }

        int removed = 0, failed = 0;
        void Delete(string path)
        {
            try
            {
                File.Delete(path);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }

        void DeleteIfEmpty(string directory)
        {
            try
            {
                if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                    removed++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }

        foreach (var file in Directory.EnumerateFiles(root, "island-*.json*", SearchOption.TopDirectoryOnly).ToList())
        {
            Delete(file);
        }

        var logs = Path.Combine(root, "logs");
        if (Directory.Exists(logs))
        {
            foreach (var file in Directory.EnumerateFiles(logs, "island-*.log", SearchOption.TopDirectoryOnly).ToList())
            {
                Delete(file);
            }

            DeleteIfEmpty(logs);
        }

        var crash = Path.Combine(root, "crash");
        if (Directory.Exists(crash))
        {
            foreach (var file in Directory.EnumerateFiles(crash, "crash-*.txt", SearchOption.TopDirectoryOnly).ToList())
            {
                Delete(file);
            }

            DeleteIfEmpty(crash);
        }

        var before = removed;
        DeleteIfEmpty(root);
        return new UserDataRemoval(removed, failed, removed > before);
    }
}
