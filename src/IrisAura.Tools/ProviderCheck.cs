using System.Runtime.InteropServices;

namespace IrisAura.Tools;

/// <summary>
/// <c>IrisAura.Tools face provider-check --dll PATH</c> (ADR 0019): loads the face sign-in credential provider DLL in this
/// ordinary process — not in LogonUI, and without registering anything — and calls the COM methods LogonUI would call,
/// in the same order, for the logon and unlock scenarios. A crash or a wrong answer here never reaches the sign-in
/// screen. The face check itself cannot run (the service pipe is SYSTEM-only), so the expected status is
/// "service not running".
/// </summary>
internal static class ProviderCheck
{
    private static readonly Guid Clsid = new("34E8C82A-3C15-4890-83B3-A61819F96551");
    private static readonly Guid IidClassFactory = new("00000001-0000-0000-C000-000000000046");
    private static readonly Guid IidProvider = new("D27C3481-5A1C-45B2-8AAA-C20EBBE8229E");
    private static readonly Guid IidCredential2 = new("FD672C54-40EA-4D6E-9B49-CFB1A7507BD7");
    private static readonly Guid IidSetUserArray = new("095C1484-1C0C-4388-9C6D-500E61BF84BD");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetUserSidFn(nint self, out nint sid);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DllGetClassObject(in Guid clsid, in Guid iid, out nint factory);

    public static int Run(string dll)
    {
        var failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  " + detail : string.Empty)}");
            if (!ok)
            {
                failures++;
            }
        }

        var module = NativeLibrary.Load(Path.GetFullPath(dll));
        var getClassObject = Marshal.GetDelegateForFunctionPointer<DllGetClassObject>(NativeLibrary.GetExport(module, "DllGetClassObject"));
        Check("unknown CLSID refused", getClassObject(Guid.NewGuid(), IidClassFactory, out _) == unchecked((int)0x80040111));
        Check("class factory", getClassObject(Clsid, IidClassFactory, out var factoryPtr) == 0 && factoryPtr != 0);
        var factory = (IClassFactory)Marshal.GetObjectForIUnknown(factoryPtr);
        Marshal.Release(factoryPtr);

        foreach (var scenario in new[] { 1 /* CPUS_LOGON */, 2 /* CPUS_UNLOCK_WORKSTATION */ })
        {
            factory.CreateInstance(0, IidProvider, out var providerPtr);
            var provider = (ICredentialProvider)Marshal.GetObjectForIUnknown(providerPtr);
            Marshal.Release(providerPtr);
            var name = scenario == 1 ? "logon" : "unlock";
            var providerUnknown = Marshal.GetIUnknownForObject(provider);
            Check($"{name}: V2 provider (ICredentialProviderSetUserArray)", Marshal.QueryInterface(providerUnknown, IidSetUserArray, out var setUsers) == 0);
            if (setUsers != 0)
            {
                Marshal.Release(setUsers);
            }

            Marshal.Release(providerUnknown);
            Check($"{name}: credential UI scenario refused", provider.SetUsageScenario(4 /* CPUS_CREDUI */, 0) == unchecked((int)0x80004001));
            Check($"{name}: SetUsageScenario", provider.SetUsageScenario(scenario, 0) == 0);
            Check($"{name}: 4 fields", provider.GetFieldDescriptorCount(out var fields) == 0 && fields == 4, $"{fields}");
            for (uint i = 0; i < fields; i++)
            {
                var hr = provider.GetFieldDescriptorAt(i, out var descriptor);
                Check($"{name}: field {i} descriptor", hr == 0 && descriptor != 0);
                if (descriptor != 0)
                {
                    var label = Marshal.ReadIntPtr(descriptor, 8); // dwFieldID(4) cpft(4) pszLabel at 8
                    Marshal.FreeCoTaskMem(label);
                    Marshal.FreeCoTaskMem(descriptor);
                }
            }

            Check($"{name}: field index out of range refused", provider.GetFieldDescriptorAt(99, out _) != 0);
            Check($"{name}: one credential, no auto-logon yet",
                provider.GetCredentialCount(out var count, out var defaultIndex, out var autoLogon) == 0 && count == 1 && autoLogon == 0,
                $"count {count}, default {defaultIndex:X}, auto {autoLogon}");
            Check($"{name}: GetCredentialAt(0)", provider.GetCredentialAt(0, out var credentialPtr) == 0 && credentialPtr != 0);
            var credential = (ICredentialProviderCredential)Marshal.GetObjectForIUnknown(credentialPtr);
            Marshal.Release(credentialPtr);
            var unknown = Marshal.GetIUnknownForObject(credential);
            Check($"{name}: per-user sign-in option (ICredentialProviderCredential2)", Marshal.QueryInterface(unknown, IidCredential2, out var credential2) == 0);
            if (credential2 != 0)
            {
                // GetUserSid is slot 20 (IUnknown 3 + ICredentialProviderCredential 17).
                var getSid = Marshal.GetDelegateForFunctionPointer<GetUserSidFn>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(credential2), 20 * IntPtr.Size));
                var hr = getSid(credential2, out var sidPtr);
                Check($"{name}: GetUserSid answers", hr is 0 or 1, hr == 0 ? "tied to the enrolled user" : "no user recorded (own tile)");
                Marshal.FreeCoTaskMem(sidPtr);
                Marshal.Release(credential2);
            }

            Marshal.Release(unknown);
            Check($"{name}: label text", credential.GetStringValue(1, out var labelPtr) == 0 && Marshal.PtrToStringUni(labelPtr) == "IrisAura Face");
            Marshal.FreeCoTaskMem(labelPtr);
            Check($"{name}: tile bitmap", credential.GetBitmapValue(0, out var bitmap) == 0 && bitmap != 0);
            DeleteObject(bitmap);
            Check($"{name}: SetSelected", credential.SetSelected(out var selectedAuto) == 0 && selectedAuto == 0);
            Pump(300);
            credential.GetStringValue(2, out var waitingPtr);
            var waiting = Marshal.PtrToStringUni(waitingPtr) ?? string.Empty;
            Marshal.FreeCoTaskMem(waitingPtr);
            Check($"{name}: camera waits for a key press on the lock screen", waiting.StartsWith("Look at the camera", StringComparison.Ordinal), waiting);
            Check($"{name}: Scan my face starts the scan", credential.CommandLinkClicked(3) == 0);

            // The worker asks the (SYSTEM-only) service pipe; from this process it cannot connect and reports that.
            string status = string.Empty;
            for (var wait = 0; wait < 160 && !status.Contains("not running", StringComparison.Ordinal); wait++)
            {
                Pump(100); // the face-scan popup animates on this thread's messages, as on LogonUI's UI thread
                credential.GetStringValue(2, out var statusPtr);
                status = Marshal.PtrToStringUni(statusPtr) ?? string.Empty;
                Marshal.FreeCoTaskMem(statusPtr);
            }

            Check($"{name}: fails closed without the service", status.Contains("not running", StringComparison.Ordinal), status);
            var serialization = new byte[32];
            Check($"{name}: no credential is returned", credential.GetSerialization(out var response, serialization, out var text, out _) == 0 && response == 0 /* CPGSR_NO_CREDENTIAL_NOT_FINISHED */,
                $"response {response}");
            Marshal.FreeCoTaskMem(text);
            Check($"{name}: steps aside for PIN / password after giving up",
                provider.GetCredentialCount(out var afterCount, out _, out var afterAuto) == 0 && afterCount == 0 && afterAuto == 0,
                $"count {afterCount}, auto {afterAuto}");
            Check($"{name}: Try again link", credential.CommandLinkClicked(3) == 0);
            Pump(200);
            Marshal.ReleaseComObject(credential);
            Marshal.ReleaseComObject(provider);
        }

        Marshal.ReleaseComObject(factory);
        Pump(12000); // let the "Try again" workers finish and the popups fade out before the process ends
        Check("popups closed themselves", FindWindowW("IrisAuraFaceScanPopup", null) == 0);
        Console.WriteLine(failures == 0 ? "All provider checks passed." : $"{failures} provider check(s) failed.");
        return failures == 0 ? 0 : 1;
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool PeekMessageW(out Msg message, nint window, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(in Msg message);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(in Msg message);

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Window;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    /// <summary>Processes window messages (timers) for <paramref name="milliseconds"/>.</summary>
    private static void Pump(int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until)
        {
            while (PeekMessageW(out var message, 0, 0, 0, 1 /* PM_REMOVE */))
            {
                TranslateMessage(message);
                DispatchMessageW(message);
            }

            Thread.Sleep(10);
        }
    }

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        void CreateInstance(nint outer, in Guid iid, out nint instance);

        void LockServer(bool lockServer);
    }

    [ComImport]
    [Guid("D27C3481-5A1C-45B2-8AAA-C20EBBE8229E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICredentialProvider
    {
        [PreserveSig] int SetUsageScenario(int scenario, uint flags);

        [PreserveSig] int SetSerialization(nint serialization);

        [PreserveSig] int Advise(nint events, nuint context);

        [PreserveSig] int UnAdvise();

        [PreserveSig] int GetFieldDescriptorCount(out uint count);

        [PreserveSig] int GetFieldDescriptorAt(uint index, out nint descriptor);

        [PreserveSig] int GetCredentialCount(out uint count, out uint defaultIndex, out int autoLogon);

        [PreserveSig] int GetCredentialAt(uint index, out nint credential);
    }

    [ComImport]
    [Guid("63913A93-40C1-481A-818D-4072FF8C70CC")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICredentialProviderCredential
    {
        [PreserveSig] int Advise(nint events);

        [PreserveSig] int UnAdvise();

        [PreserveSig] int SetSelected(out int autoLogon);

        [PreserveSig] int SetDeselected();

        [PreserveSig] int GetFieldState(uint field, out int state, out int interactive);

        [PreserveSig] int GetStringValue(uint field, out nint value);

        [PreserveSig] int GetBitmapValue(uint field, out nint bitmap);

        [PreserveSig] int GetCheckboxValue(uint field, out int check, out nint label);

        [PreserveSig] int GetSubmitButtonValue(uint field, out uint adjacent);

        [PreserveSig] int GetComboBoxValueCount(uint field, out uint items, out uint selected);

        [PreserveSig] int GetComboBoxValueAt(uint field, uint item, out nint value);

        [PreserveSig] int SetStringValue(uint field, [MarshalAs(UnmanagedType.LPWStr)] string value);

        [PreserveSig] int SetCheckboxValue(uint field, int check);

        [PreserveSig] int SetComboBoxSelectedValue(uint field, uint selected);

        [PreserveSig] int CommandLinkClicked(uint field);

        [PreserveSig] int GetSerialization(out int response, [Out] byte[] serialization, out nint statusText, out int statusIcon);

        [PreserveSig] int ReportResult(int status, int subStatus, out nint statusText, out int statusIcon);
    }
}
