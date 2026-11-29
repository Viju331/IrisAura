using System.IO;
using System.Text.Json;

namespace IrisAura.Face.Lab;

/// <summary>The user's recorded decision (BLUEPRINT §7.6 step 1). Holds no biometric data.</summary>
public sealed record ConsentRecord(bool Agreed, DateTimeOffset At, int NoticeVersion);

/// <summary>Consent decision in <c>%LocalAppData%\IrisAura\FaceLab\consent.json</c>; removed by "Erase all face data".</summary>
public sealed class ConsentStore(string? path = null)
{
    /// <summary>Bumped whenever the notice text changes materially, so the user is asked again.</summary>
    public const int NoticeVersion = 1;

    private readonly string _path = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IrisAura", "FaceLab", "consent.json");

    public ConsentRecord? Load()
    {
        try
        {
            var record = File.Exists(_path) ? JsonSerializer.Deserialize<ConsentRecord>(File.ReadAllText(_path)) : null;
            return record?.NoticeVersion == NoticeVersion ? record : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(bool agreed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(new ConsentRecord(agreed, DateTimeOffset.UtcNow, NoticeVersion)));
    }

    public bool Delete()
    {
        if (!File.Exists(_path))
        {
            return false;
        }

        File.Delete(_path);
        return true;
    }
}
