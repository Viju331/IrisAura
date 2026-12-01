using System.Runtime.InteropServices;
using System.Security.Principal;

namespace IrisAura.Face.SignIn;

/// <summary>
/// Maps the stored account to this PC's local user SID (documented NetAPI32). A Microsoft account's
/// "MicrosoftAccount\email" name translates to its cloud SID, not to the local account linked to it, so the linked local
/// user is found through USER_INFO_24.usri24_internet_principal_name.
/// </summary>
public static partial class LocalAccounts
{
    private const int FilterNormalAccount = 0x2;

    /// <summary>The local SID for (<paramref name="domain"/>, <paramref name="user"/>), or null.</summary>
    public static string? SidFor(string domain, string user)
    {
        if (string.Equals(domain, "MicrosoftAccount", StringComparison.OrdinalIgnoreCase))
        {
            return SidForInternetIdentity(user);
        }

        try
        {
            return ((SecurityIdentifier)new NTAccount(domain, user).Translate(typeof(SecurityIdentifier))).Value;
        }
        catch (IdentityNotMappedException)
        {
            return null;
        }
    }

    /// <summary>The local user whose linked Microsoft account is <paramref name="email"/>.</summary>
    public static string? SidForInternetIdentity(string email)
    {
        foreach (var name in LocalUserNames())
        {
            if (NetUserGetInfo(null, name, 24, out var buffer) != 0)
            {
                continue;
            }

            try
            {
                var info = Marshal.PtrToStructure<UserInfo24>(buffer);
                if (info.InternetIdentity && string.Equals(Marshal.PtrToStringUni(info.InternetPrincipalName), email, StringComparison.OrdinalIgnoreCase)
                    && info.UserSid != 0)
                {
                    return new SecurityIdentifier(info.UserSid).Value;
                }
            }
            finally
            {
                NetApiBufferFree(buffer);
            }
        }

        return null;
    }

    private static List<string> LocalUserNames()
    {
        var names = new List<string>();
        nint resume = 0;
        int status;
        do
        {
            status = NetUserEnum(null, 0, FilterNormalAccount, out var buffer, -1, out var read, out _, ref resume);
            try
            {
                if (status is 0 or 234)
                {
                    for (var i = 0; i < read; i++)
                    {
                        if (Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, i * IntPtr.Size)) is { } name)
                        {
                            names.Add(name);
                        }
                    }
                }
            }
            finally
            {
                if (buffer != 0)
                {
                    NetApiBufferFree(buffer);
                }
            }
        }
        while (status == 234); // ERROR_MORE_DATA

        return names;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UserInfo24
    {
        [MarshalAs(UnmanagedType.Bool)] public bool InternetIdentity;
        public uint Flags;
        public nint InternetProviderName;
        public nint InternetPrincipalName;
        public nint UserSid;
    }

    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int NetUserEnum(string? server, int level, int filter, out nint buffer, int maxLength, out int read, out int total, ref nint resume);

    [LibraryImport("netapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int NetUserGetInfo(string? server, string user, int level, out nint buffer);

    [LibraryImport("netapi32.dll")]
    private static partial int NetApiBufferFree(nint buffer);
}
