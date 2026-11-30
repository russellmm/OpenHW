using System.Diagnostics;

namespace OpenHW.Hardware.Windows;

/// <summary>
/// Notices an NVIDIA driver update while a process keeps NVML loaded (Windows, 2026-11-30). A driver installed without a
/// reboot replaces System32\nvml.dll, but a process that already loaded the old one keeps it — .NET never unloads a
/// DllImport library — and the old NVML against the new kernel driver still reads, yet refuses every fan write with
/// NVML_ERROR_OPERATING_SYSTEM (17). Only a new process loads the new NVML, so the helper restarts once the change is
/// seen and has stayed put for <see cref="Settle"/> (an install writes files and resets adapters for a while).
/// </summary>
public sealed class NvmlDriverWatch
{
    /// <summary>How long a new nvml.dll version must stay unchanged before it counts.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(30);

    private readonly Func<string?> _version;
    private readonly Func<long> _now;
    private string? _pending;
    private long _pendingSince;

    /// <summary>Watches System32\nvml.dll's file version.</summary>
    public NvmlDriverWatch() : this(DiskVersion, () => Environment.TickCount64) { }

    /// <summary>For tests: the version on disk (null = missing or unreadable) and the clock (ms) are given.</summary>
    public NvmlDriverWatch(Func<string?> version, Func<long> nowMs)
    {
        _version = version;
        _now = nowMs;
        Loaded = version();
    }

    /// <summary>The version when the watch started: the NVML this process has (or will have) loaded.</summary>
    public string? Loaded { get; }

    /// <summary>The new version once it differs from <see cref="Loaded"/> and has been settled; null until then.</summary>
    public string? Check()
    {
        var now = _version();
        // Null mid-install, or unchanged. No driver at start counts too: a first install needs a new process as well.
        if (now is null || now == Loaded) { _pending = null; return null; }
        if (now != _pending) { _pending = now; _pendingSince = _now(); return null; }
        return _now() - _pendingSince >= (long)Settle.TotalMilliseconds ? now : null;
    }

    public static string? DiskVersion()
    {
        try
        {
            var path = Path.Combine(Environment.SystemDirectory, "nvml.dll");
            return File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
