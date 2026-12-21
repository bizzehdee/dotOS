using DotKernel.DeviceSubsystem;
using DotKernel.Drivers;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The Device subsystem's driver index (#51, plan §8.1): the most specific match wins, then the newest version, then the
/// name; a node no driver matches gets none; and the crash count a restart's back-off reads.
/// </summary>
public sealed class DriverIndexTests
{
    [Fact]
    public void AnExactDeviceBeatsAClassAndALongerClassBeatsAShorter()
    {
        var index = new DriverIndex();
        index.Add(Driver("class-wide", "1.0.0", "pci-class:01"));
        index.Add(Driver("class-narrow", "1.0.0", "pci-class:01:08:02"));
        index.Add(Driver("exact", "0.1.0", "pci:1af4:1042"));

        Assert.Equal("exact", index.Best(["pci-class:01", "pci-class:01:08:02", "pci:1af4:1042"], out var key)!.Name);
        Assert.Equal("pci:1af4:1042", key);
        Assert.Equal("class-narrow", index.Best(["pci-class:01", "pci-class:01:08:02"], out _)!.Name);
        Assert.Equal("class-wide", index.Best(["pci-class:01"], out _)!.Name);
        Assert.Null(index.Best(["pci:dead:beef"], out var none));
        Assert.Equal(string.Empty, none);
    }

    [Fact]
    public void AmongEqualMatchesTheNewestVersionThenTheNameWins()
    {
        var index = new DriverIndex();
        index.Add(Driver("old", "1.9.9", "dt:arm,pl011"));
        index.Add(Driver("new", "1.10.0", "dt:arm,pl011"));
        index.Add(Driver("also-new", "1.10.0", "dt:arm,pl011"));
        Assert.Equal("also-new", index.Best(["dt:arm,pl011"], out _)!.Name);

        Assert.True(DriverIndex.CompareVersions("1.10.0", "1.9.9") > 0);
        Assert.True(DriverIndex.CompareVersions("2.0.0", "10.0") > 0);           // malformed is older than any
        Assert.Equal(0, DriverIndex.CompareVersions("0.1.0", "0.1.0"));
        Assert.True(DriverIndex.CompareVersions("1.0.0.0", "0.0.1") < 0);
    }

    [Fact]
    public void ANameIsIndexedOnce()
    {
        var index = new DriverIndex();
        Assert.True(index.Add(Driver("edu", "0.1.0", "pci:1234:11e8")));
        Assert.False(index.Add(Driver("edu", "0.2.0", "pci:1234:11e8")));
        Assert.Equal(1, index.Count);
        Assert.NotNull(index.Find("edu"));
        Assert.Null(index.Find("other"));
    }

    [Fact]
    public void CrashesCountWithinTheWindowOnly()
    {
        var driver = Driver("edu", "0.1.0", "pci:1234:11e8");
        Assert.Equal(1, driver.RecordCrash(1_000, 100));
        Assert.Equal(2, driver.RecordCrash(1_050, 100));
        Assert.Equal(2, driver.RecordCrash(1_140, 100));                          // the first is now outside the window
    }

    [Fact]
    public void ADeviceGetsTheLowestNameNoCurrentDeviceHas()
    {
        var driver = Driver("edu", "0.1.0", "pci:1234:11e8");
        var taken = new HashSet<string> { "edu.0", "edu.2" };
        Assert.Equal("edu.1", driver.NameFor(taken.Contains));
        taken.Add("edu.1");
        Assert.Equal("edu.3", driver.NameFor(taken.Contains));
        Assert.Equal("edu.0", driver.NameFor(_ => false));                        // once edu.0 has gone, it is given again
    }

    private static IndexedDriver Driver(string name, string version, string match) =>
        new(name, version, [match], DriverResources.Mmio, "drivers/" + name + "/driver.elf");
}
