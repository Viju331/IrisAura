using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace IrisAura.Face.SignIn.Setup;

/// <summary>
/// The recovery kit checks shown before setup (ADR 0019): another enabled administrator account, and whether C: is
/// encrypted (then the BitLocker recovery key is needed for Windows Recovery). Documented NetAPI32 and WMI calls only.
/// The window runs as administrator.
/// </summary>
internal static partial class RecoveryChecks
{
    private const int SidTypeUser = 1;
    private const uint UfAccountDisable = 0x2;
    private const uint UfScript = 0x1;
    private const uint UfDontExpirePassword = 0x10000;
    private const uint UserPrivUser = 1;
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>Enabled administrator accounts other than the current user (names only).</summary>
    public static IReadOnlyList<string> OtherAdministrators()
    {
        var result = new List<string>();
        var me = WindowsIdentity.GetCurrent().User;
        var group = GroupName();
        nint buffer = 0;
        try
        {
            if (NetLocalGroupGetMembers(null, group, 2, out buffer, -1, out var read, out _, 0) != 0)
            {
                return result;
            }

            var size = Marshal.SizeOf<LocalGroupMembersInfo2>();
            for (var i = 0; i < read; i++)
            {
                var info = Marshal.PtrToStructure<LocalGroupMembersInfo2>(buffer + (i * size));
                if (info.SidUsage != SidTypeUser)
                {
                    continue;
                }

                var sid = new SecurityIdentifier(info.Sid);
                if (sid == me)
                {
                    continue;
                }

                var name = Marshal.PtrToStringUni(info.DomainAndName) ?? sid.Value;
                var local = name.Split('\\').LastOrDefault() ?? name;
                if (IsEnabled(local))
                {
                    result.Add(name);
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

        return result;
    }

    /// <summary>Creates a local administrator (password never expires). Returns null, or a message without the password.</summary>
    public static string? CreateAdministrator(string name, string password)
    {
        var info = new UserInfo1
        {
            Name = name,
            Password = password,
            Privilege = UserPrivUser,
            Comment = "Second administrator (IrisAura face sign-in recovery kit)",
            Flags = UfScript | UfDontExpirePassword,
        };
        var status = NetUserAdd(null, 1, ref info, out _);
        info.Password = null;
        if (status != 0)
        {
            return status switch
            {
                2224 => "An account with that name already exists.",
                2245 => "Windows refused that password (too short or too simple for this PC's rules).",
                _ => $"Windows could not create the account (error {status}).",
            };
        }

        var member = new LocalGroupMembersInfo3 { DomainAndName = $"{Environment.MachineName}\\{name}" };
        var added = NetLocalGroupAddMembers(null, GroupName(), 3, ref member, 1);
        return added == 0 ? null : $"The account was created but could not be made an administrator (error {added}).";
    }

    /// <summary>true = C: is protected by BitLocker / device encryption; false = not; null = unknown.</summary>
    public static bool? SystemDriveEncrypted()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftVolumeEncryption",
                "SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter = 'C:'");
            foreach (ManagementObject volume in searcher.Get())
            {
                using (volume)
                {
                    return Convert.ToUInt32(volume["ProtectionStatus"], System.Globalization.CultureInfo.InvariantCulture) == 1;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string GroupName() =>
        ((NTAccount)Administrators.Translate(typeof(NTAccount))).Value.Split('\\').Last();

    private static bool IsEnabled(string user)
    {
        if (NetUserGetInfo(null, user, 1, out var buffer) != 0)
        {
            return true; // not a local account (domain/Microsoft-linked): assume usable
        }

        try
        {
            return (Marshal.PtrToStructure<UserInfo1Out>(buffer).Flags & UfAccountDisable) == 0;
        }
        finally
        {
            NetApiBufferFree(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LocalGroupMembersInfo2
    {
        public nint Sid;
        public int SidUsage;
        public nint DomainAndName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LocalGroupMembersInfo3
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string DomainAndName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo1
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Password;
        public uint PasswordAge;
        public uint Privilege;
        [MarshalAs(UnmanagedType.LPWStr)] public string? HomeDir;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Comment;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ScriptPath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UserInfo1Out
    {
        public nint Name;
        public nint Password;
        public uint PasswordAge;
        public uint Privilege;
        public nint HomeDir;
        public nint Comment;
        public uint Flags;
        public nint ScriptPath;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupGetMembers(string? server, string group, int level, out nint buffer, int maxLength, out int read, out int total, nint resume);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupAddMembers(string? server, string group, int level, ref LocalGroupMembersInfo3 member, int count);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserAdd(string? server, int level, ref UserInfo1 info, out int error);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserGetInfo(string? server, string user, int level, out nint buffer);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(nint buffer);
}
