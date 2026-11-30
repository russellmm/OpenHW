using OpenHW.Hardware.Windows;
using Xunit;

namespace OpenHW.Tests;

public sealed class NvmlDriverWatchTests
{
    private string? _disk = "32.0.16.2101";
    private long _now;
    private NvmlDriverWatch New() => new(() => _disk, () => _now);
    private static readonly long Settle = (long)NvmlDriverWatch.Settle.TotalMilliseconds;

    [Fact]
    public void Unchanged_never_fires()
    {
        var watch = New();
        _now += 10 * Settle;
        Assert.Null(watch.Check());
        Assert.Equal("32.0.16.2101", watch.Loaded);
    }

    [Fact]
    public void A_new_version_fires_once_settled()
    {
        var watch = New();
        _disk = "32.0.16.2140";
        Assert.Null(watch.Check()); // just seen
        _now += Settle - 1;
        Assert.Null(watch.Check());
        _now += 1;
        Assert.Equal("32.0.16.2140", watch.Check());
    }

    [Fact]
    public void Missing_mid_install_or_still_changing_restarts_the_wait()
    {
        var watch = New();
        _disk = "32.0.16.2130";
        Assert.Null(watch.Check());
        _now += Settle - 1;
        _disk = null; // the installer removed it for a moment
        Assert.Null(watch.Check());
        _disk = "32.0.16.2140";
        Assert.Null(watch.Check());
        _now += Settle - 1;
        Assert.Null(watch.Check());
        _now += 1;
        Assert.Equal("32.0.16.2140", watch.Check());
    }

    [Fact]
    public void Put_back_before_settling_does_nothing()
    {
        var watch = New();
        _disk = "32.0.16.2140";
        Assert.Null(watch.Check());
        _disk = "32.0.16.2101"; // rolled back
        _now += 2 * Settle;
        Assert.Null(watch.Check());
    }

    [Fact]
    public void A_first_install_fires_too()
    {
        _disk = null;
        var watch = New();
        _disk = "32.0.16.2140";
        Assert.Null(watch.Check());
        _now += Settle;
        Assert.Equal("32.0.16.2140", watch.Check()); // the process found no NVML at start; a new one will
    }
}
