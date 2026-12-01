using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using IrisAura.Face.Core;

namespace IrisAura.Face.Security;

/// <summary>The stored gallery could not be read (tampered, wrong user, key deleted, other model).</summary>
public sealed class VaultException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What <see cref="TemplateVault.EraseAll"/> removed.</summary>
public sealed record EraseReport(bool GalleryDeleted, int TempFilesDeleted, bool KeyDeleted, bool FolderEmpty);

/// <summary>
/// Protected storage for a user's face gallery (BLUEPRINT §7.6 step 4, §9.3).
/// <list type="bullet">
/// <item>Each save encrypts the gallery with a fresh AES-256-GCM data key; the data key is wrapped with an RSA-2048 key
///   held by the <b>TPM</b> (Microsoft Platform Crypto Provider) when available, otherwise a non-exportable software
///   CNG key (<see cref="IsHardwareBacked"/> = false is shown to the user).</item>
/// <item>The ciphertext is bound to the Windows user (SID in the authenticated data) and the format version.</item>
/// <item>The folder gets an explicit ACL: the user and SYSTEM only.</item>
/// <item><see cref="EraseAll"/> deletes the gallery, leftovers and the key itself (crypto-shredding).</item>
/// </list>
/// Embeddings are never logged.
/// </summary>
public sealed class TemplateVault
{
    public const string DefaultKeyName = "IrisAura Face Template Key";
    public const string PlatformProvider = "Microsoft Platform Crypto Provider";
    private const string FileName = "gallery.irisaura";
    private const int FileFormat = 1;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly string _folder;
    private readonly bool _machineKey;
    private readonly string _keyName;
    private readonly bool _tryTpm;

    /// <param name="folder">Storage folder (default <c>%LocalAppData%\IrisAura\Face</c>).</param>
    /// <param name="keyName">CNG key name (tests use their own).</param>
    /// <param name="tryTpm">Use the TPM when available (tests pass false).</param>
    /// <param name="machineKey">
    /// A machine key instead of a per-user key (ADR 0019: the LocalSystem face sign-in service). Machine keys are
    /// usable by LocalSystem and administrators only.
    /// </param>
    public TemplateVault(string? folder = null, string keyName = DefaultKeyName, bool tryTpm = true, bool machineKey = false)
    {
        _folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IrisAura", "Face");
        _keyName = keyName;
        _tryTpm = tryTpm;
        _machineKey = machineKey;
    }

    private CngKeyOpenOptions OpenOptions => _machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None;

    public string FilePath => Path.Combine(_folder, FileName);

    public bool HasGallery => File.Exists(FilePath);

    /// <summary>Whether the wrapping key lives in the TPM (known after the first save or load).</summary>
    public bool? IsHardwareBacked { get; private set; }

    public void Save(FaceGallery gallery)
    {
        if (gallery.Validate() is { } invalid)
        {
            throw new VaultException(invalid);
        }

        EnsureFolder();
        using var rsa = OpenOrCreateKey(out var provider);
        var dataKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            var plaintext = JsonSerializer.SerializeToUtf8Bytes(gallery, Json);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(dataKey, 16))
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData());
            }

            CryptographicOperations.ZeroMemory(plaintext);
            var (wrapped, padding) = Wrap(rsa, dataKey);
            var record = new VaultFile(FileFormat, provider, padding, Convert.ToBase64String(wrapped), Convert.ToBase64String(nonce), Convert.ToBase64String(tag), Convert.ToBase64String(ciphertext));

            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(record, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    /// <summary>The stored gallery, or <see langword="null"/> when nothing is enrolled.</summary>
    /// <exception cref="VaultException">The file cannot be decrypted or is invalid.</exception>
    public FaceGallery? Load()
    {
        if (!HasGallery)
        {
            return null;
        }

        VaultFile record;
        try
        {
            record = JsonSerializer.Deserialize<VaultFile>(File.ReadAllText(FilePath), Json) ?? throw new VaultException("Empty gallery file.");
        }
        catch (JsonException ex)
        {
            throw new VaultException("The gallery file is damaged.", ex);
        }

        if (record.Format != FileFormat)
        {
            throw new VaultException($"Unsupported gallery file format {record.Format}.");
        }

        if (!CngKey.Exists(_keyName, new CngProvider(record.Provider), OpenOptions))
        {
            throw new VaultException("The protection key is gone (erased or another device); enrol again.");
        }

        using var rsa = new RSACng(CngKey.Open(_keyName, new CngProvider(record.Provider), OpenOptions));
        IsHardwareBacked = record.Provider == PlatformProvider;
        byte[]? dataKey = null;
        try
        {
            dataKey = rsa.Decrypt(Convert.FromBase64String(record.WrappedKey), record.Padding == "OaepSHA256" ? RSAEncryptionPadding.OaepSHA256 : RSAEncryptionPadding.OaepSHA1);
            var ciphertext = Convert.FromBase64String(record.Ciphertext);
            var plaintext = new byte[ciphertext.Length];
            using (var aes = new AesGcm(dataKey, 16))
            {
                aes.Decrypt(Convert.FromBase64String(record.Nonce), ciphertext, Convert.FromBase64String(record.Tag), plaintext, AssociatedData());
            }

            var gallery = JsonSerializer.Deserialize<FaceGallery>(plaintext, Json) ?? throw new VaultException("Empty gallery.");
            CryptographicOperations.ZeroMemory(plaintext);
            return gallery.Validate() is { } invalid ? throw new VaultException(invalid) : gallery;
        }
        catch (CryptographicException ex)
        {
            throw new VaultException("The gallery could not be decrypted (changed, another user, or another device).", ex);
        }
        finally
        {
            if (dataKey is not null)
            {
                CryptographicOperations.ZeroMemory(dataKey);
            }
        }
    }

    /// <summary>
    /// One-action deletion (BLUEPRINT §7.6 step 6): the gallery, any temporary files in the folder, and the protection
    /// key (in either provider), so a copy of the file made earlier can no longer be decrypted.
    /// </summary>
    public EraseReport EraseAll()
    {
        var gallery = false;
        var temps = 0;
        if (Directory.Exists(_folder))
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
                gallery = true;
            }

            foreach (var temp in Directory.EnumerateFiles(_folder, "*.tmp"))
            {
                File.Delete(temp);
                temps++;
            }
        }

        var keyDeleted = false;
        foreach (var provider in new[] { PlatformProvider, CngProvider.MicrosoftSoftwareKeyStorageProvider.Provider })
        {
            try
            {
                if (CngKey.Exists(_keyName, new CngProvider(provider), OpenOptions))
                {
                    using var key = CngKey.Open(_keyName, new CngProvider(provider), OpenOptions);
                    key.Delete();
                    keyDeleted = true;
                }
            }
            catch (CryptographicException)
            {
                // Provider not available on this device.
            }
        }

        var empty = !Directory.Exists(_folder) || !Directory.EnumerateFileSystemEntries(_folder).Any();
        IsHardwareBacked = null;
        return new EraseReport(gallery, temps, keyDeleted, empty);
    }

    private static byte[] AssociatedData() =>
        Encoding.UTF8.GetBytes($"IrisAura.FaceGallery.v{FileFormat}|{WindowsIdentity.GetCurrent().User?.Value}");

    private static (byte[] Wrapped, string Padding) Wrap(RSA rsa, byte[] dataKey)
    {
        try
        {
            return (rsa.Encrypt(dataKey, RSAEncryptionPadding.OaepSHA256), "OaepSHA256");
        }
        catch (CryptographicException)
        {
            return (rsa.Encrypt(dataKey, RSAEncryptionPadding.OaepSHA1), "OaepSHA1"); // some TPMs only offer OAEP-SHA1
        }
    }

    private RSACng OpenOrCreateKey(out string provider)
    {
        if (_tryTpm)
        {
            try
            {
                var tpm = new CngProvider(PlatformProvider);
                var key = CngKey.Exists(_keyName, tpm, OpenOptions) ? CngKey.Open(_keyName, tpm, OpenOptions) : Create(tpm);
                provider = PlatformProvider;
                IsHardwareBacked = true;
                return new RSACng(key);
            }
            catch (CryptographicException)
            {
                // No usable TPM: fall back to the software provider (reported to the user).
            }
        }

        var software = CngProvider.MicrosoftSoftwareKeyStorageProvider;
        var softKey = CngKey.Exists(_keyName, software, OpenOptions) ? CngKey.Open(_keyName, software, OpenOptions) : Create(software);
        provider = software.Provider;
        IsHardwareBacked = false;
        return new RSACng(softKey);
    }

    private CngKey Create(CngProvider provider)
    {
        var parameters = new CngKeyCreationParameters
        {
            Provider = provider,
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Decryption,
            KeyCreationOptions = _machineKey ? CngKeyCreationOptions.MachineKey : CngKeyCreationOptions.None,
        };
        parameters.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
        return CngKey.Create(CngAlgorithm.Rsa, _keyName, parameters);
    }

    private void EnsureFolder()
    {
        var info = Directory.CreateDirectory(_folder);
        var user = WindowsIdentity.GetCurrent().User!;
        var security = new DirectorySecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    private sealed record VaultFile(int Format, string Provider, string Padding, string WrappedKey, string Nonce, string Tag, string Ciphertext);
}
