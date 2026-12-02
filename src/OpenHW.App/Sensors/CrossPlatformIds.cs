using System.Text.RegularExpressions;
using OpenHW.Hardware;

namespace OpenHW.App.Sensors;

/// <summary>
/// Saved sensor ids that came from the other system. Linux and Windows mostly share ids (GPUs by UUID, BMC sensors by
/// SDR name, Windows' kernel-sensor reader copies Linux's hwmon ids), but a few readings come from a different source
/// on each and so carry a different id. A settings file copied between them (widget tiles, tray icons, alerts, names,
/// layout) would otherwise point at "Not present". This first applies <see cref="HwmonRenumbering"/>, then — for an id
/// still not present — tries its equivalent on this system, taken only when exactly one current sensor matches.
/// Sensors one system doesn't have at all (Windows' WHEA counters, Linux's EDAC) stay as they are.
/// </summary>
public sealed partial class CrossPlatformIds : ISensorIdMap
{
    private readonly HashSet<string> _ids;
    private readonly HwmonRenumbering _hwmon;
    private readonly Dictionary<string, int> _driveHwmon = new(StringComparer.Ordinal); // drive identity → hwmon number (Linux)

    /// <summary>
    /// Equivalent ids, Windows first. A hwmon id's number is a placeholder: <see cref="HwmonRenumbering"/> finds the
    /// chip's current number, so these work in both directions.
    /// </summary>
    internal static readonly (string Windows, string Linux)[] Pairs =
    [
        // CPU socket power and its PPT limit: Windows reads HSMP itself; Linux gets them from the amd_hsmp hwmon driver.
        ("hsmp:socket-power", "hwmon:amd_hsmp_hwmon:0:power:1"),
        ("hsmp:ppt-limit", "hwmon:amd_hsmp_hwmon:0:power:1:cap"),
    ];

    public CrossPlatformIds(IEnumerable<HardwareItem> inventory, IEnumerable<NvmeDevice>? drives = null)
    {
        var items = inventory.ToList();
        _ids = items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        _hwmon = new HwmonRenumbering(items);
        foreach (var d in drives ?? [])
            if (d.HwmonPath is { } path && HwmonNumber().Match(Path.GetFileName(path)) is { Success: true } m)
                _driveHwmon[d.Identity] = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    public string Id(string id)
    {
        if (_ids.Contains(id)) return id;
        var renumbered = _hwmon.Id(id);
        if (renumbered != id) return renumbered;
        foreach (var candidate in Equivalents(id))
        {
            var current = _ids.Contains(candidate) ? candidate : _hwmon.Id(candidate);
            if (_ids.Contains(current)) return current;
        }
        return id;
    }

    public string Group(string key) => _hwmon.Group(key);

    private IEnumerable<string> Equivalents(string id)
    {
        var hwmon = HwmonId().Match(id);
        foreach (var (windows, linux) in Pairs)
        {
            if (id == windows) yield return linux;
            else if (hwmon.Success && HwmonId().Match(linux) is { Success: true } l &&
                     l.Groups["chip"].Value == hwmon.Groups["chip"].Value && l.Groups["rest"].Value == hwmon.Groups["rest"].Value)
                yield return windows;
        }
        // NVMe drive temperatures: Windows reads the SMART log ("nvme-health:<drive>:temp:<n>", 0 = composite); Linux
        // has the nvme hwmon driver ("hwmon:nvme:<hwmon>:temp:<n+1>"). The drive identity is the same hash on both.
        // Windows → Linux only: a Linux id names the drive by its hwmon number, which Windows can't know.
        if (NvmeTemp().Match(id) is { Success: true } t && _driveHwmon.TryGetValue(t.Groups[1].Value, out var number))
            yield return $"hwmon:nvme:{number}:temp:{int.Parse(t.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) + 1}";
    }

    [GeneratedRegex(@"^hwmon:(?<chip>[^:]+):[0-9]+:(?<rest>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex HwmonId();

    [GeneratedRegex(@"^nvme-health:([0-9a-f]+):temp:([0-9]{1,2})$", RegexOptions.CultureInvariant)]
    private static partial Regex NvmeTemp();

    [GeneratedRegex(@"^hwmon([0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex HwmonNumber();
}
