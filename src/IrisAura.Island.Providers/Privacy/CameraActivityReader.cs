using System.Diagnostics;
using System.Runtime.InteropServices;
using Serilog;

namespace IrisAura.Island.Providers.Privacy;

/// <summary>
/// Processes streaming from a camera, from Media Foundation's documented sensor activity monitor
/// (<c>MFCreateSensorActivityMonitor</c>, mfsensorgroup.dll, Windows 10 1703+). Windows 11 build 26300 stopped updating
/// the capability consent store (KI-088), so this is the camera signal for the privacy indicator. Event-driven: Media
/// Foundation calls back when a camera's users change; nothing runs in between. Reads process ids only; no frames, no
/// device or app names are logged.
/// </summary>
public sealed partial class CameraActivityReader : IDisposable
{
    private const uint MfVersion = 0x00020070; // MF_SDK_VERSION 0x0002 << 16 | MF_API_VERSION 0x0070
    private const uint MfStartupLite = 1;

    private readonly object _gate = new();
    private readonly Dictionary<string, HashSet<uint>> _streaming = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, string> _names = [];
    private readonly Callback _callback;
    private IMFSensorActivityMonitor? _monitor;
    private bool _mfStarted;

    /// <param name="changed">Called on a Media Foundation thread when a camera's users change.</param>
    public CameraActivityReader(Action changed)
    {
        _callback = new Callback(this, changed);
        Start();
    }

    /// <summary>Whether Windows accepted the monitor (false on very old builds or without Media Foundation).</summary>
    public bool IsAvailable => _monitor is not null;

    /// <summary>Process names (without .exe) streaming from any camera now, sorted, distinct.</summary>
    public IReadOnlyList<string> ActiveCameraProcesses()
    {
        List<uint> pids;
        lock (_gate)
        {
            pids = [.. _streaming.Values.SelectMany(s => s).Distinct()];
        }

        var result = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pid in pids)
        {
            if (NameOf(pid) is { Length: > 0 } name)
            {
                result.Add(name);
            }
        }

        return [.. result];
    }

    public void Dispose()
    {
        try
        {
            _monitor?.Stop();
        }
        catch (COMException)
        {
        }

        if (_monitor is not null)
        {
            Marshal.ReleaseComObject(_monitor);
            _monitor = null;
        }

        if (_mfStarted)
        {
            MFShutdown();
            _mfStarted = false;
        }
    }

    private void Start()
    {
        try
        {
            _mfStarted = MFStartup(MfVersion, MfStartupLite) >= 0;
            var callback = Marshal.GetComInterfaceForObject<Callback, IMFSensorActivitiesReportCallback>(_callback);
            try
            {
                var hr = MFCreateSensorActivityMonitor(callback, out var monitor);
                if (hr < 0 || monitor == 0)
                {
                    Log.Information("Camera activity monitor unavailable (0x{Code:X8})", hr);
                    return;
                }

                try
                {
                    _monitor = (IMFSensorActivityMonitor)Marshal.GetObjectForIUnknown(monitor);
                }
                finally
                {
                    Marshal.Release(monitor);
                }
            }
            finally
            {
                Marshal.Release(callback);
            }

            var started = _monitor.Start();
            if (started < 0)
            {
                Log.Information("Camera activity monitor did not start (0x{Code:X8})", started);
                Marshal.ReleaseComObject(_monitor);
                _monitor = null;
            }
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException)
        {
            Log.Information("Camera activity monitor unavailable ({Error})", ex.GetType().Name);
            _monitor = null;
        }
    }

    private void OnReport(IMFSensorActivitiesReport report)
    {
        var update = new Dictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
        if (report.GetCount(out var devices) < 0)
        {
            return;
        }

        for (uint d = 0; d < devices; d++)
        {
            if (report.GetActivityReport(d, out var device) < 0 || device is null)
            {
                continue;
            }

            try
            {
                var key = SymbolicLink(device) ?? $"#{d}";
                var pids = new HashSet<uint>();
                if (device.GetProcessCount(out var processes) >= 0)
                {
                    for (uint p = 0; p < processes; p++)
                    {
                        if (device.GetProcessActivity(p, out var activity) < 0 || activity is null)
                        {
                            continue;
                        }

                        try
                        {
                            if (activity.GetStreamingState(out var streaming) >= 0 && streaming != 0
                                && activity.GetProcessId(out var pid) >= 0 && pid != 0)
                            {
                                pids.Add(pid);
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(activity);
                        }
                    }
                }

                update[key] = pids;
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }

        lock (_gate)
        {
            foreach (var (key, pids) in update)
            {
                _streaming[key] = pids; // a device reported with no streaming process is cleared
            }

            var live = _streaming.Values.SelectMany(s => s).ToHashSet();
            foreach (var gone in _names.Keys.Where(pid => !live.Contains(pid)).ToList())
            {
                _names.Remove(gone); // process ids are reused: forget names of processes no longer streaming
            }
        }
    }

    private static string? SymbolicLink(IMFSensorActivityReport device)
    {
        const int Chars = 1024;
        var buffer = Marshal.AllocCoTaskMem(Chars * sizeof(char));
        try
        {
            return device.GetSymbolicLink(buffer, Chars, out _) >= 0 ? Marshal.PtrToStringUni(buffer) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    private string? NameOf(uint pid)
    {
        lock (_gate)
        {
            if (_names.TryGetValue(pid, out var cached))
            {
                return cached;
            }
        }

        string name;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null; // exited meanwhile
        }

        lock (_gate)
        {
            _names[pid] = name;
        }

        return name;
    }

    [LibraryImport("mfplat.dll")]
    private static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    private static partial int MFShutdown();

    [LibraryImport("mfsensorgroup.dll")]
    private static partial int MFCreateSensorActivityMonitor(nint callback, out nint monitor);

    // ---- Media Foundation sensor activity interfaces (mfidl.h, Windows SDK 10.0.26100; methods in vtable order) ----

    [ComImport]
    [Guid("39DC7F4A-B141-4719-813C-A7F46162A2B8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSensorProcessActivity
    {
        [PreserveSig]
        int GetProcessId(out uint pid);

        [PreserveSig]
        int GetStreamingState(out int streaming);

        [PreserveSig]
        int GetStreamingMode(out int mode);

        [PreserveSig]
        int GetReportTime(out long fileTime);
    }

    [ComImport]
    [Guid("3E8C4BE1-A8C2-4528-90DE-2851BDE5FEAD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSensorActivityReport
    {
        [PreserveSig]
        int GetFriendlyName(nint buffer, uint chars, out uint written);

        [PreserveSig]
        int GetSymbolicLink(nint buffer, uint chars, out uint written);

        [PreserveSig]
        int GetProcessCount(out uint count);

        [PreserveSig]
        int GetProcessActivity(uint index, out IMFSensorProcessActivity? activity);
    }

    [ComImport]
    [Guid("683F7A5E-4A19-43CD-B1A9-DBF4AB3F7777")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSensorActivitiesReport
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetActivityReport(uint index, out IMFSensorActivityReport? report);

        [PreserveSig]
        int GetActivityReportByDeviceName([MarshalAs(UnmanagedType.LPWStr)] string symbolicLink, out IMFSensorActivityReport? report);
    }

    [ComImport]
    [Guid("DE5072EE-DBE3-46DC-8A87-B6F631194751")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSensorActivitiesReportCallback
    {
        [PreserveSig]
        int OnActivitiesReport(IMFSensorActivitiesReport report);
    }

    [ComImport]
    [Guid("D0CEF145-B3F4-4340-A2E5-7A5080CA05CB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSensorActivityMonitor
    {
        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();
    }

    /// <summary>The callback object Media Foundation calls (any thread); never throws back into it.</summary>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    internal sealed class Callback(CameraActivityReader owner, Action changed) : IMFSensorActivitiesReportCallback
    {
        public int OnActivitiesReport(IMFSensorActivitiesReport report)
        {
            try
            {
                owner.OnReport(report);
                changed();
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or InvalidOperationException)
            {
                Log.Information("Camera activity report unreadable ({Error})", ex.GetType().Name);
            }
            finally
            {
                if (report is not null)
                {
                    Marshal.ReleaseComObject(report);
                }
            }

            return 0;
        }
    }
}
