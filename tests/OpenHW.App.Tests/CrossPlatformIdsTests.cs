using OpenHW.App.Settings;
using OpenHW.App.Sensors;
using OpenHW.Hardware;
using Xunit;

namespace OpenHW.App.Tests;

public sealed class CrossPlatformIdsTests
{
    private const string DriveA = "2f612211e3133992688a0f5f32c37e7fc00920f30d3f4f777438e51ee63c4f48";
    private const string DriveB = "66b4284936219e2bed66079ebce9d2dba60d681c49de4c9960f9183efe4ad921";

    private static HardwareItem Item(string id, string group = "g") =>
        new() { Id = id, Name = id, Kind = HardwareKind.Temperature, Backend = "test", Group = group };

    private static NvmeDevice Drive(string identity, string? hwmon) =>
        new("nvme0", "0000:a9:00.0", "model", "fw", identity, hwmon, "/sys/class/nvme/nvme0");

    // This Linux boot: HSMP on hwmon10, drive A on hwmon1, drive B on hwmon3.
    private static readonly CrossPlatformIds Linux = new([
        Item("hwmon:amd_hsmp_hwmon:10:power:1", "amd_hsmp_hwmon (hwmon10)"),
        Item("hwmon:amd_hsmp_hwmon:10:power:1:cap", "amd_hsmp_hwmon (hwmon10)"),
        Item("hwmon:k10temp:9:temp:1", "k10temp (hwmon9)"),
        Item("hwmon:nvme:1:temp:1", "nvme (hwmon1)"), Item("hwmon:nvme:1:temp:2", "nvme (hwmon1)"),
        Item("hwmon:nvme:3:temp:1", "nvme (hwmon3)"),
        Item($"nvme-health:{DriveA}:smart:wear"), Item("nvml:GPU-1:temp:core"), Item("bmc:DIMMD1_Temp"),
    ], [Drive(DriveA, "/sys/class/nvme/nvme0/hwmon1"), Drive(DriveB, "/sys/class/nvme/nvme1/hwmon3")]);

    // Windows: HSMP read directly, NVMe temperatures from the SMART log, Linux-style kernel-sensor ids.
    private static readonly CrossPlatformIds Windows = new([
        Item("hsmp:socket-power"), Item("hsmp:ppt-limit"), Item("hwmon:k10temp:0:temp:1", "k10temp (hwmon0)"),
        Item($"nvme-health:{DriveA}:temp:0"), Item("nvml:GPU-1:temp:core"),
    ], [Drive(DriveA, null)]);

    [Fact]
    public void WindowsIdsFindTheirLinuxSensor()
    {
        Assert.Equal("hwmon:amd_hsmp_hwmon:10:power:1", Linux.Id("hsmp:socket-power"));
        Assert.Equal("hwmon:amd_hsmp_hwmon:10:power:1:cap", Linux.Id("hsmp:ppt-limit"));
        Assert.Equal("hwmon:k10temp:9:temp:1", Linux.Id("hwmon:k10temp:0:temp:1"));
        Assert.Equal("hwmon:nvme:1:temp:1", Linux.Id($"nvme-health:{DriveA}:temp:0"));
        Assert.Equal("hwmon:nvme:1:temp:2", Linux.Id($"nvme-health:{DriveA}:temp:1"));
        Assert.Equal("hwmon:nvme:3:temp:1", Linux.Id($"nvme-health:{DriveB}:temp:0"));
    }

    [Fact]
    public void LinuxIdsFindTheirWindowsSensor()
    {
        Assert.Equal("hsmp:socket-power", Windows.Id("hwmon:amd_hsmp_hwmon:10:power:1"));
        Assert.Equal("hsmp:ppt-limit", Windows.Id("hwmon:amd_hsmp_hwmon:7:power:1:cap"));
        Assert.Equal("hwmon:k10temp:0:temp:1", Windows.Id("hwmon:k10temp:9:temp:1"));
    }

    [Fact]
    public void SharedMissingAndUnknownIdsAreLeftAlone()
    {
        Assert.Equal("nvml:GPU-1:temp:core", Linux.Id("nvml:GPU-1:temp:core"));
        Assert.Equal("bmc:DIMMD1_Temp", Linux.Id("bmc:DIMMD1_Temp"));
        Assert.Equal("whea:corrected", Linux.Id("whea:corrected"));                  // Windows only: stays
        Assert.Equal($"nvme-health:{DriveA}:temp:5", Linux.Id($"nvme-health:{DriveA}:temp:5")); // no such channel
        Assert.Equal("nvme-health:ffff:temp:0", Linux.Id("nvme-health:ffff:temp:0"));          // unknown drive
        Assert.Equal("hwmon:nvme:1:temp:1", Windows.Id("hwmon:nvme:1:temp:1"));               // Linux drive number: no guess
        Assert.Equal(AppSettings.CpuTemperature, Linux.Id(AppSettings.CpuTemperature));
    }

    [Fact]
    public void AWidgetCopiedFromWindowsShowsOnLinux()
    {
        var settings = new AppSettings
        {
            WidgetIcons = [new() { SensorId = "hsmp:socket-power" }, new() { SensorId = "hwmon:k10temp:0:temp:1" }, new() { SensorId = "nvml:GPU-1:temp:core" }],
        };
        Assert.True(settings.Remap(Linux));
        Assert.Equal(["hwmon:amd_hsmp_hwmon:10:power:1", "hwmon:k10temp:9:temp:1", "nvml:GPU-1:temp:core"], settings.WidgetIcons.Select(t => t.SensorId));
        Assert.False(settings.Remap(Linux));
    }
}
