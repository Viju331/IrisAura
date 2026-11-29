using System.Text.RegularExpressions;

namespace IrisAura.Island.Diagnostics;

/// <summary>
/// Removes personal identifiers from diagnostic text before it is written to a crash report or support file
/// (BLUEPRINT §10 Phase 9 "privacy-safe diagnostics"): the profile folder, user and machine names, account SIDs and
/// email addresses. Logs already avoid user content by design; this is the second line of defence.
/// </summary>
public sealed partial class Redactor(string? userProfile, string? userName, string? machineName)
{
    public static Redactor ForCurrentUser { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);

    public string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        if (!string.IsNullOrEmpty(userProfile) && userProfile.Length > 3)
        {
            text = text.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            text = text.Replace(userProfile.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }

        text = Sid().Replace(text, "<sid>");
        text = Email().Replace(text, "<email>");
        // The machine name first: it often contains the user name ("ASHA-LAPTOP").
        text = ReplaceWord(text, machineName, "<machine>");
        text = ReplaceWord(text, userName, "<user>");
        return text;
    }

    private static string ReplaceWord(string text, string? word, string replacement) =>
        string.IsNullOrEmpty(word) || word.Length < 2
            ? text
            : Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}])", replacement, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    [GeneratedRegex(@"S-1-5-21(-\d+){3,4}", RegexOptions.CultureInvariant)]
    private static partial Regex Sid();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();
}
