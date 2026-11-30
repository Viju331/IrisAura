using System.IO;
using System.Runtime.InteropServices;
using IrisAura.Island.Providers.Notifications;
using Serilog;
using Windows.Management.Deployment;

namespace IrisAura.Island.Engine;

/// <summary>Result of registering or removing the identity package; <see cref="Message"/> is shown in Settings.</summary>
public sealed record IdentityResult(bool Succeeded, string Message);

/// <summary>
/// The Island's sparse identity package (BLUEPRINT §8.6.9; ADR 0015). Registered per user, only when the user turns
/// notifications on in Settings, with the Island's own folder as the external location; no admin rights. Package
/// identity starts with the next Island process, so the Island restarts itself afterwards. Documented PackageManager
/// APIs only.
/// </summary>
public static class IdentityPackage
{
    public const string PackageName = "IrisAura.Island";
    public const string FileName = "IrisAura.Island.Identity.msix";

    /// <summary>The signed package shipped next to the exe (by the MSI or scripts/build-identity-package.ps1).</summary>
    public static string PackagePath => Path.Combine(AppContext.BaseDirectory, FileName);

    public static bool IsShipped => File.Exists(PackagePath);

    /// <summary>This process has package identity.</summary>
    public static bool HasIdentity => UserNotificationSource.HasPackageIdentity();

    /// <summary>The package is registered for the current user (whether or not this process has identity yet).</summary>
    public static bool IsRegistered()
    {
        try
        {
            return Find().Count > 0;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Registers the package for the current user (replacing an older registration).</summary>
    public static async Task<IdentityResult> RegisterAsync()
    {
        if (!IsShipped)
        {
            return new IdentityResult(false, "The notification package is missing from the Island's folder. Repair or reinstall IrisAura Island.");
        }

        try
        {
            var manager = new PackageManager();
            foreach (var old in Find())
            {
                await manager.RemovePackageAsync(old.Id.FullName, RemovalOptions.PreserveApplicationData);
            }

            var options = new AddPackageOptions
            {
                ExternalLocationUri = new Uri(AppContext.BaseDirectory),
                ForceUpdateFromAnyVersion = true,
            };
            var result = await manager.AddPackageByUriAsync(new Uri(PackagePath), options);
            if (result.ExtendedErrorCode is { } error)
            {
                Log.Warning("Identity package registration failed (0x{Code:X8})", error.HResult);
                return new IdentityResult(false, Explain(error.HResult));
            }

            Log.Information("Identity package registered for this user");
            return new IdentityResult(true, "Notifications are turned on. The Island restarts once to use them.");
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or ArgumentException or IOException)
        {
            Log.Warning("Identity package registration failed ({Error}, 0x{Code:X8})", ex.GetType().Name, ex.HResult);
            return new IdentityResult(false, Explain(ex.HResult));
        }
    }

    /// <summary>
    /// Removes the package for the current user (Settings "Turn off", uninstall). Windows closes running processes of the
    /// package while removing it, so an Island with identity that calls this is closed (the caller starts its
    /// replacement first).
    /// </summary>
    public static async Task<IdentityResult> UnregisterAsync()
    {
        try
        {
            var manager = new PackageManager();
            var removed = 0;
            foreach (var package in Find())
            {
                await manager.RemovePackageAsync(package.Id.FullName);
                removed++;
            }

            Log.Information("Identity package removed for this user ({Count})", removed);
            return new IdentityResult(true, removed > 0 ? "Notifications are turned off." : "Notifications were not turned on.");
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warning("Identity package removal failed ({Error}, 0x{Code:X8})", ex.GetType().Name, ex.HResult);
            return new IdentityResult(false, "The notification package could not be removed.");
        }
    }

    /// <summary>A short explanation of a deployment error (no paths or user data).</summary>
    public static string Explain(int hresult) => unchecked((uint)hresult) switch
    {
        0x800B0109 or 0x800B0100 or 0x80073CF0 =>
            "Windows does not trust the package's signing certificate. Development builds need the IrisAura development certificate in Trusted People on this PC (scripts/new-dev-cert.ps1 -TrustOnThisMachine).",
        0x80073CFF or 0x80073D2E =>
            "Windows does not allow installing this package here. Check Settings → System → For developers (\"Install apps from any source\").",
        0x80073CF3 => "The package does not match this version of Windows.",
        0x80073D06 => "A newer notification package is already registered.",
        _ => $"Windows could not register the notification package (0x{hresult:X8}).",
    };

    private static List<Windows.ApplicationModel.Package> Find() =>
        [.. new PackageManager().FindPackagesForUser(string.Empty).Where(p => p.Id.Name == PackageName)];
}
