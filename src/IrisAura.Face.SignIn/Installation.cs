using System.Diagnostics;
using System.Security;
using Microsoft.Win32;

namespace IrisAura.Face.SignIn;

/// <summary>
/// Install-time work for the face sign-in MSI and the setup window (ADR 0019): the "IrisAura Face Sign-in" SYSTEM task,
/// the sign-in tile registration and the complete removal. Uses schtasks.exe and the registry only (documented).
/// </summary>
public static class Installation
{
    public const string TaskName = "IrisAura Face Sign-in";
    public const string Clsid = "{34E8C82A-3C15-4890-83B3-A61819F96551}";
    public const string ProviderDll = "IrisAura.Face.CredentialProvider.dll";
    private const string ProvidersKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\" + Clsid;
    private const string ClassKey = @"SOFTWARE\Classes\CLSID\" + Clsid;
    public const string SettingsKey = @"SOFTWARE\IrisAura\FaceSignIn";

    /// <summary>The scheduled-task definition: at boot, as SYSTEM, no time limit, restart every minute on failure.</summary>
    public static string TaskXml(string exePath)
    {
        var exe = SecurityElement.Escape(exePath);
        var folder = SecurityElement.Escape(Path.GetDirectoryName(exePath) ?? string.Empty);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>IrisAura face sign-in service (ADR 0019)</Description></RegistrationInfo>
              <Triggers><BootTrigger><Enabled>true</Enabled></BootTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <RestartOnFailure><Interval>PT1M</Interval><Count>999</Count></RestartOnFailure>
                <StartWhenAvailable>true</StartWhenAvailable>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author"><Exec><Command>"{exe}"</Command><Arguments>serve</Arguments><WorkingDirectory>{folder}</WorkingDirectory></Exec></Actions>
            </Task>
            """;
    }

    /// <summary>Creates (or replaces) the SYSTEM task for this exe and starts it. Returns 0 on success.</summary>
    public static int InstallTask()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("No process path.");
        var xml = Path.Combine(Path.GetTempPath(), $"irisaura-face-task-{Environment.ProcessId}.xml");
        File.WriteAllText(xml, TaskXml(exe), System.Text.Encoding.Unicode);
        try
        {
            StopServices();
            RecordUserSidFromCredential();
            var created = Schtasks($"/Create /TN \"{TaskName}\" /XML \"{xml}\" /F");
            return created == 0 ? Schtasks($"/Run /TN \"{TaskName}\"") : created;
        }
        finally
        {
            File.Delete(xml);
        }
    }

    /// <summary>
    /// Complete removal (MSI uninstall, as SYSTEM): unregister the tile first, then stop and delete the task, then erase the
    /// face templates, the stored password and their TPM keys. Never touches Windows' own sign-in.
    /// </summary>
    public static int Uninstall()
    {
        UnregisterTile();
        Schtasks($"/End /TN \"{TaskName}\"");
        Schtasks($"/Delete /TN \"{TaskName}\" /F");
        StopServices();
        try
        {
            SignInStore.Gallery().EraseAll();
            SignInStore.Credential().Erase();
            if (Directory.Exists(SignInStore.Folder))
            {
                Directory.Delete(SignInStore.Folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            return 1;
        }

        return 0;
    }

    /// <summary>
    /// Registers the "IrisAura Face" tile for the DLL in <paramref name="folder"/> (administrator) and records the enrolled
    /// user's SID, so the tile is a sign-in option of that user (selected by default, scan starts at once).
    /// </summary>
    public static void RegisterTile(string folder, string? userSid = null)
    {
        var dll = Path.Combine(folder, ProviderDll);
        if (!File.Exists(dll))
        {
            throw new FileNotFoundException("The sign-in tile DLL is missing.", dll);
        }

        using (var cls = Registry.LocalMachine.CreateSubKey(ClassKey))
        {
            cls.SetValue(string.Empty, "IrisAura Face");
        }

        using (var server = Registry.LocalMachine.CreateSubKey(ClassKey + @"\InprocServer32"))
        {
            server.SetValue(string.Empty, dll);
            server.SetValue("ThreadingModel", "Apartment");
        }

        using (var provider = Registry.LocalMachine.CreateSubKey(ProvidersKey))
        {
            provider.SetValue(string.Empty, "IrisAura Face");
        }

        using var settings = Registry.LocalMachine.CreateSubKey(SettingsKey);
        settings.SetValue("Disabled", 0, RegistryValueKind.DWord);
        if (!string.IsNullOrEmpty(userSid))
        {
            settings.SetValue("UserSid", userSid);
        }
    }

    /// <summary>
    /// For a setup made before the SID was recorded: as SYSTEM, read the stored account and resolve its SID (a Microsoft
    /// account maps to the local user linked to it, LocalAccounts).
    /// </summary>
    public static void RecordUserSidFromCredential()
    {
        if (!IsTileRegistered())
        {
            return;
        }

        using var settings = Registry.LocalMachine.CreateSubKey(SettingsKey);
        if (settings.GetValue("UserSid") is string { Length: > 0 })
        {
            return;
        }

        try
        {
            if (SignInStore.Credential().Load() is { } credential)
            {
                if (LocalAccounts.SidFor(credential.Domain, credential.User) is { } sid)
                {
                    settings.SetValue("UserSid", sid);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.Principal.IdentityNotMappedException or System.Security.Cryptography.CryptographicException or IOException or SystemException)
        {
            // Unknown: the tile stays a separate tile until setup is run again.
        }
    }

    public static bool IsTileRegistered()
    {
        using var key = Registry.LocalMachine.OpenSubKey(ProvidersKey);
        return key is not null;
    }

    /// <summary>Removes the tile registration (and the kill-switch key).</summary>
    public static void UnregisterTile()
    {
        Registry.LocalMachine.DeleteSubKeyTree(ProvidersKey, throwOnMissingSubKey: false);
        Registry.LocalMachine.DeleteSubKeyTree(ClassKey, throwOnMissingSubKey: false);
        Registry.LocalMachine.DeleteSubKeyTree(SettingsKey, throwOnMissingSubKey: false);
        using var parent = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\IrisAura", writable: true);
        if (parent is not null && parent.SubKeyCount == 0 && parent.ValueCount == 0)
        {
            Registry.LocalMachine.DeleteSubKey(@"SOFTWARE\IrisAura", throwOnMissingSubKey: false);
        }
    }

    private static void StopServices()
    {
        foreach (var process in Process.GetProcessesByName("IrisAura.Face.SignIn"))
        {
            using (process)
            {
                if (process.Id != Environment.ProcessId)
                {
                    try
                    {
                        process.Kill();
                        process.WaitForExit(3000);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                    }
                }
            }
        }
    }

    private static int Schtasks(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit(30_000);
        return p.ExitCode;
    }
}
