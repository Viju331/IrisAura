using System.Text;

namespace IrisAura.Face.SignIn;

/// <summary>
/// Line protocol on the face sign-in pipes (ADR 0019). One request line, then response lines, UTF-8. Fields that can
/// contain any character are base64. The credential provider (C++) parses only the verify response:
/// <c>OK &lt;b64 domain&gt; &lt;b64 user&gt; &lt;b64 password&gt;</c> or <c>NO &lt;reason&gt;</c>.
/// </summary>
public static class Protocol
{
    /// <summary>SYSTEM only: the credential provider in LogonUI asks for a face check.</summary>
    public const string VerifyPipe = "IrisAura.Face.SignIn";

    /// <summary>SYSTEM and Administrators: setup, status, test, remove.</summary>
    public const string AdminPipe = "IrisAura.Face.SignIn.Admin";

    public const string Verify = "VERIFY";

    public static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    public static string Unb64(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(value));

    /// <summary>The verify answer for a match.</summary>
    public static string Match(string domain, string user, string password) => $"OK {B64(domain)} {B64(user)} {B64(password)}";

    /// <summary>The verify answer without a match (reason: no-face, no-match, not-enrolled, cooldown, camera, busy).</summary>
    public static string NoMatch(string reason) => $"NO {reason}";

    /// <summary>Parses a verify answer (tests and the setup command's "test").</summary>
    public static (bool Matched, string? Domain, string? User, string? Password, string? Reason) ParseVerify(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 4 && parts[0] == "OK")
        {
            return (true, Unb64(parts[1]), Unb64(parts[2]), Unb64(parts[3]), null);
        }

        return (false, null, null, null, parts.Length > 1 ? parts[1] : "invalid");
    }
}
