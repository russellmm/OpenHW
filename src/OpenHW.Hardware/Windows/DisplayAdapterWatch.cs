using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OpenHW.Hardware.Windows;

/// <summary>
/// Counts display-adapter arrivals and removals (Plug and Play, GUID_DEVINTERFACE_DISPLAY_ADAPTER). The NVIDIA driver
/// restarts a card's adapter when Windows reconfigures it (after moving cards to other slots, a driver update, a TDR):
/// NVML's device handles from before are then dangling, and reading one crashed the app (2026-11-28, an access
/// violation in nvmlDeviceGetTemperature two minutes after boot). <see cref="WindowsGpuExtras"/> closes NVML when the
/// count moves and opens it again once the adapters have been quiet for a while.
/// </summary>
[SupportedOSPlatform("windows")]
public static class DisplayAdapterWatch
{
    private static readonly Guid DisplayAdapter = new("5b45201d-f2f2-4f3b-85bb-30ff1f953599");
    private static long _changes;
    private static long _lastChangeTicks;
    private static nint _registration;
    private static readonly object Gate = new();
    // The callback must stay alive as long as the registration: it is never unregistered (lives with the process).
    private static readonly Callback Handler = OnEvent;

    /// <summary>Arrivals and removals since the watch started (0 if it couldn't start).</summary>
    public static long Changes { get { Start(); return Interlocked.Read(ref _changes); } }

    /// <summary>When the last arrival or removal was seen (Environment.TickCount64), or 0.</summary>
    public static long LastChangeTicks => Interlocked.Read(ref _lastChangeTicks);

    /// <summary>Registers once; true when Windows accepted the registration.</summary>
    public static bool Start()
    {
        lock (Gate)
        {
            if (_registration != 0) return true;
            var filter = new NotifyFilter
            {
                Size = (uint)Marshal.SizeOf<NotifyFilter>(),
                FilterType = 0, // CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE
                ClassGuid = DisplayAdapter,
            };
            var rc = CM_Register_Notification(ref filter, 0, Marshal.GetFunctionPointerForDelegate(Handler), out var handle);
            if (rc != 0) return false;
            _registration = handle;
            return true;
        }
    }

    /// <summary>Counts a change by hand (tests, or a reader that saw the driver drop a card).</summary>
    public static void Note()
    {
        Interlocked.Exchange(ref _lastChangeTicks, Environment.TickCount64);
        Interlocked.Increment(ref _changes);
    }

    private static uint OnEvent(nint notify, nint context, uint action, nint data, uint size)
    {
        if (action is 0 or 1) Note(); // CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL / …REMOVAL
        return 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint Callback(nint notify, nint context, uint action, nint data, uint size);

    // CM_NOTIFY_FILTER: cbSize, Flags, FilterType, Reserved, then a union whose largest member is
    // WCHAR InstanceId[MAX_DEVICE_ID_LEN = 200] (416 bytes in all); the interface filter uses its first 16 bytes.
    [StructLayout(LayoutKind.Explicit, Size = 416)]
    private struct NotifyFilter
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(8)] public uint FilterType;
        [FieldOffset(12)] public uint Reserved;
        [FieldOffset(16)] public Guid ClassGuid;
    }

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Register_Notification(ref NotifyFilter filter, nint context, nint callback, out nint notify);
}
