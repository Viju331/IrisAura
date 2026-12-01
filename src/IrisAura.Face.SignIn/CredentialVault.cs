using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace IrisAura.Face.SignIn;

/// <summary>The Windows account the face signs in to.</summary>
/// <param name="Domain">"MicrosoftAccount" for a Microsoft account, the PC name for a local account.</param>
/// <param name="User">The Microsoft account email, or the local user name.</param>
/// <param name="Password">The account password (owner-approved, ADR 0019).</param>
public sealed record StoredCredential(string Domain, string User, string Password);

/// <summary>
/// The owner-approved password store (ADR 0019): the credential is encrypted with a random AES-256-GCM key, and that key
/// is wrapped by an RSA <b>machine</b> key in the TPM (Microsoft Platform Crypto Provider; non-exportable). Machine keys
/// are usable only by LocalSystem and administrators, and the file sits in a folder only SYSTEM can open. The password
/// is never logged. <see cref="Erase"/> deletes the file and the key, so earlier copies can no longer be decrypted.
/// </summary>
public sealed class CredentialVault(string folder, string keyName = CredentialVault.DefaultKeyName)
{
    public const string DefaultKeyName = "IrisAura Face Sign-in Credential Key";
    public const string PlatformProvider = "Microsoft Platform Crypto Provider";
    private const string FileName = "credential.irisaura";
    private static readonly byte[] AssociatedData = "IrisAura.Face.SignIn.Credential.v1"u8.ToArray();

    public string FilePath => Path.Combine(folder, FileName);

    public bool HasCredential => File.Exists(FilePath);

    /// <summary>Whether the wrapping key is in the TPM (after a save or load).</summary>
    public bool? IsHardwareBacked { get; private set; }

    public void Save(StoredCredential credential)
    {
        SignInStore.EnsureSystemFolder(folder);
        using var rsa = OpenOrCreateKey(out var provider);
        var dataKey = RandomNumberGenerator.GetBytes(32);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(credential);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(dataKey, 16))
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData);
            }

            var (wrapped, padding) = Wrap(rsa, dataKey);
            var record = new SealedRecord(1, provider, padding, Convert.ToBase64String(wrapped), Convert.ToBase64String(nonce), Convert.ToBase64String(tag), Convert.ToBase64String(ciphertext));
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(record));
            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public StoredCredential? Load()
    {
        if (!HasCredential)
        {
            return null;
        }

        var record = JsonSerializer.Deserialize<SealedRecord>(File.ReadAllText(FilePath)) ?? throw new CryptographicException("Empty credential file.");
        using var rsa = new RSACng(CngKey.Open(keyName, new CngProvider(record.Provider), CngKeyOpenOptions.MachineKey));
        IsHardwareBacked = record.Provider == PlatformProvider;
        var dataKey = rsa.Decrypt(Convert.FromBase64String(record.WrappedKey), record.Padding == "OaepSHA256" ? RSAEncryptionPadding.OaepSHA256 : RSAEncryptionPadding.OaepSHA1);
        var ciphertext = Convert.FromBase64String(record.Ciphertext);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using (var aes = new AesGcm(dataKey, 16))
            {
                aes.Decrypt(Convert.FromBase64String(record.Nonce), ciphertext, Convert.FromBase64String(record.Tag), plaintext, AssociatedData);
            }

            return JsonSerializer.Deserialize<StoredCredential>(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>Deletes the file and the key (both providers).</summary>
    public void Erase()
    {
        if (File.Exists(FilePath))
        {
            File.Delete(FilePath);
        }

        foreach (var provider in new[] { PlatformProvider, CngProvider.MicrosoftSoftwareKeyStorageProvider.Provider })
        {
            try
            {
                if (CngKey.Exists(keyName, new CngProvider(provider), CngKeyOpenOptions.MachineKey))
                {
                    using var key = CngKey.Open(keyName, new CngProvider(provider), CngKeyOpenOptions.MachineKey);
                    key.Delete();
                }
            }
            catch (CryptographicException)
            {
                // provider not available
            }
        }
    }

    private static (byte[] Wrapped, string Padding) Wrap(RSA rsa, byte[] dataKey)
    {
        try
        {
            return (rsa.Encrypt(dataKey, RSAEncryptionPadding.OaepSHA256), "OaepSHA256");
        }
        catch (CryptographicException)
        {
            return (rsa.Encrypt(dataKey, RSAEncryptionPadding.OaepSHA1), "OaepSHA1");
        }
    }

    private RSACng OpenOrCreateKey(out string provider)
    {
        foreach (var name in new[] { PlatformProvider, CngProvider.MicrosoftSoftwareKeyStorageProvider.Provider })
        {
            try
            {
                var p = new CngProvider(name);
                var key = CngKey.Exists(keyName, p, CngKeyOpenOptions.MachineKey)
                    ? CngKey.Open(keyName, p, CngKeyOpenOptions.MachineKey)
                    : Create(p);
                provider = name;
                IsHardwareBacked = name == PlatformProvider;
                return new RSACng(key);
            }
            catch (CryptographicException) when (name == PlatformProvider)
            {
                // No usable TPM: software machine key (reported by "status").
            }
        }

        throw new CryptographicException("No key storage provider is available.");
    }

    private CngKey Create(CngProvider provider)
    {
        var parameters = new CngKeyCreationParameters
        {
            Provider = provider,
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Decryption,
            KeyCreationOptions = CngKeyCreationOptions.MachineKey,
        };
        parameters.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
        return CngKey.Create(CngAlgorithm.Rsa, keyName, parameters);
    }

    private sealed record SealedRecord(int Format, string Provider, string Padding, string WrappedKey, string Nonce, string Tag, string Ciphertext);
}

/// <summary>Where face sign-in keeps its data: %ProgramData%\IrisAura\FaceSignIn, readable by SYSTEM only.</summary>
public static class SignInStore
{
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "IrisAura", "FaceSignIn");

    public static string GalleryFolder => Path.Combine(Folder, "face");

    public static string LogFolder => Path.Combine(Folder, "logs");

    public const string GalleryKeyName = "IrisAura Face Sign-in Template Key";

    public static Security.TemplateVault Gallery() => new(GalleryFolder, GalleryKeyName, tryTpm: true, machineKey: true);

    public static CredentialVault Credential() => new(Folder);

    /// <summary>Creates <paramref name="folder"/> with access for SYSTEM only (no inheritance from ProgramData).</summary>
    public static void EnsureSystemFolder(string folder)
    {
        var info = Directory.CreateDirectory(folder);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var security = new DirectorySecurity();
        security.SetOwner(system);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }
}
