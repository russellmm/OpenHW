using OpenHW.App.Power;
using OpenHW.Hardware;
using Xunit;

namespace OpenHW.App.Tests;

/// <summary>A BMC zone that drives several headers shows each header's RPM (Zone1 = CPU_FAN and CPU_OPT).</summary>
public sealed class FanZoneRpmTests
{
    [Fact]
    public void TheHeadersComeFromTheFirmwaresZoneLabel()
    {
        Assert.Equal(["CPU_FAN", "CPU_OPT"], FanControlWindow.ZoneHeaders(AsusBmcFans.Labels[0], AsusBmcFans.Sensors[0]));
        Assert.Equal(["CHA_FAN1"], FanControlWindow.ZoneHeaders(AsusBmcFans.Labels[1], AsusBmcFans.Sensors[1]));
        Assert.Equal(["W_PUMP+"], FanControlWindow.ZoneHeaders(AsusBmcFans.Labels[6], AsusBmcFans.Sensors[6]));
        Assert.Equal(["CPU_FAN"], FanControlWindow.ZoneHeaders("Zone1", "CPU_FAN")); // no list: the zone's own sensor
    }

    [Fact]
    public void EachHeadersRpmIsShownOnTheSmallerLine()
    {
        var readings = new Dictionary<string, double?> { ["bmc:CPU_FAN"] = 480, ["bmc:CPU_OPT"] = 840, ["bmc:CHA_FAN1"] = 1440 };
        double? Read(string id) => readings.GetValueOrDefault(id);
        IReadOnlyList<(string?, string)> zone1 = [("CPU_FAN", "bmc:CPU_FAN"), ("CPU_OPT", "bmc:CPU_OPT")];
        Assert.Equal("CPU_FAN 480 RPM   CPU_OPT 840 RPM", FanControlWindow.HeaderRpms(zone1, Read)); // the smaller line
        Assert.Equal([("CPU_FAN", "480"), ("CPU_OPT", "840")], FanControlWindow.HeaderReadings(zone1, Read)); // "RPM" drawn smaller
        Assert.Equal("", FanControlWindow.RpmText(zone1, Read)); // nothing after the duty
        Assert.Equal("", FanControlWindow.HeaderRpms([(null, "bmc:CHA_FAN1")], Read));
        Assert.EndsWith("440 RPM", FanControlWindow.RpmText([(null, "bmc:CHA_FAN1")], Read)); // a single fan: after the duty, as before
        readings["bmc:CPU_OPT"] = null; // a header with nothing connected reads nothing: left out
        Assert.Equal("CPU_FAN 480 RPM", FanControlWindow.HeaderRpms(zone1, Read));
    }
}
