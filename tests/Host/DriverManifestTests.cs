using DotKernel.Drivers;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// A driver package's manifest (#50, plan §8.1): what is written reads back the same, every rule of the parser refuses
/// what breaks it, and the driver ABI check takes the same major with an equal or lower minor.
/// </summary>
public sealed class DriverManifestTests
{
    private const string Valid = """
        ; a comment, and blank lines

        name        = virtio-blk
        version     = 1.2.0
        abi         = 1.0       ; the ABI it was built for
        kind        = device
        arch        = x64, arm64, riscv64
        interfaces  = IBlockDevice
        boot_start  = true
        match       = pci:1af4:1042
        match       = dt:virtio,mmio
        capabilities= mmio, irq, dma
        """;

    [Fact]
    public void ParsesThePlansExampleAndWritesItBack()
    {
        Assert.True(DriverManifest.TryParse(Valid, out var manifest, out var error), error);
        Assert.Equal("virtio-blk", manifest.Name);
        Assert.Equal("1.2.0", manifest.Version);
        Assert.Equal("1.0", manifest.Abi);
        Assert.Equal(DriverKind.Device, manifest.Kind);
        Assert.Equal(DriverInstances.Shared, manifest.Instances);
        Assert.Equal(["x64", "arm64", "riscv64"], manifest.Architectures);
        Assert.Equal(["IBlockDevice"], manifest.Interfaces);
        Assert.True(manifest.BootStart);
        Assert.Equal(["pci:1af4:1042", "dt:virtio,mmio"], manifest.Matches);
        Assert.Equal(DriverResources.Mmio | DriverResources.Irq | DriverResources.Dma, manifest.Capabilities);

        Assert.True(DriverManifest.TryParse(manifest.Write(), out var again, out error), error);
        Assert.Equal(manifest.Write(), again.Write());
    }

    [Fact]
    public void FeedsNamesTheSubsystemsADriverFeedsAndIsLeftOutWhenNone()
    {
        Assert.True(DriverManifest.TryParse(Valid + "\nfeeds = time, input", out var feeding, out var error), error);
        Assert.Equal(DriverFeeds.Input | DriverFeeds.Time, feeding.Feeds);
        Assert.Contains("feeds = input, time", feeding.Write());
        Assert.True(DriverManifest.TryParse(feeding.Write(), out var again, out error), error);
        Assert.Equal(feeding.Feeds, again.Feeds);

        Assert.True(DriverManifest.TryParse(Valid, out var plain, out error), error);
        Assert.Equal(DriverFeeds.None, plain.Feeds);
        Assert.DoesNotContain("feeds", plain.Write());
    }

    [Fact]
    public void SettingsAreKeptAsConfigLinesAndWrittenBack()
    {
        Assert.True(DriverManifest.TryParse(Valid + "\nconfig.speed = int 5\nconfig.name = string fast one\n", out var manifest, out var error), error);
        Assert.Equal(["config.speed = int 5", "config.name = string fast one"], manifest.Settings);
        Assert.True(DriverManifest.TryParse(manifest.Write(), out var again, out error), error);
        Assert.Equal(manifest.Settings, again.Settings);
        Assert.False(DriverManifest.TryParse(Valid + "\nconfig. = int 1\n", out _, out _));
    }

    public static TheoryData<string, string> Breakages => new()
    {
        { "name = Virtio-Blk", "a bad name" },
        { "name = -x", "a bad name" },
        { "version = 1.2", "a bad version" },
        { "version = 1.02.0", "a bad version" },
        { "abi = 1", "a bad abi" },
        { "kind = gpu", "a bad kind" },
        { "arch = x64, sparc", "an unknown architecture" },
        { "arch = x64, x64", "a repeated item" },
        { "interfaces = I Block", "a bad interface name" },
        { "boot_start = yes", "a bad boot_start" },
        { "match = pci:1AF4:1042", "a bad match key" },
        { "match = pci:1af4", "a bad match key" },
        { "match = pci-class:1:8:2", "a bad match key" },
        { "match = acpi:pnp0303", "a bad match key" },
        { "match = dt:Arm,PL011", "a bad match key" },
        { "match = usb-class:03:01", "a bad match key" },
        { "match = firewire:12", "a bad match key" },
        { "match = bus:Pci-Host", "a bad match key" },
        { "match = bus:", "a bad match key" },
        { "match = pci:1af4:1042", "a repeated match key" },
        { "match = fs:fat32", "the wrong kind" },
        { "capabilities = mmio, root", "an unknown capability" },
        { "feeds = input, display", "an unknown subsystem to feed" },
        { "feeds = time, time", "a repeated item" },
        { "colour = blue", "an unknown key" },
        { "kind = device", "appears twice" },
        { "just text", "is not 'key = value'" },
    };

    [Theory]
    [InlineData("bus:pci-host")]
    [InlineData("bus:platform-dt")]
    public void BusKeysAreMatchKeys(string key) => Assert.True(DriverManifest.IsValidMatch(key));

    [Theory]
    [MemberData(nameof(Breakages))]
    public void RefusesEachBrokenRule(string line, string expected)
    {
        var text = line.StartsWith("match", StringComparison.Ordinal) || line == "kind = device"
            ? Valid + "\n" + line
            : Replace(Valid, line);
        Assert.False(DriverManifest.TryParse(text, out var manifest, out var error));
        Assert.Contains(expected, error);
        Assert.Empty(manifest.Name);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("version")]
    [InlineData("abi")]
    [InlineData("kind")]
    [InlineData("arch")]
    public void RequiresEachCoreKey(string key)
    {
        var text = string.Join("\n", Valid.Split('\n').Where(l => !l.TrimStart().StartsWith(key + " ", StringComparison.Ordinal) && !l.TrimStart().StartsWith(key + "=", StringComparison.Ordinal)));
        Assert.False(DriverManifest.TryParse(text, out _, out var error));
        Assert.Equal($"no '{key}'", error);
    }

    /// <summary>Every kind of access is read back as it was written.</summary>
    [Theory]
    [InlineData(DriverResources.Firmware, "firmware")]
    [InlineData(DriverResources.Mmio | DriverResources.Irq | DriverResources.Dma | DriverResources.IoPorts | DriverResources.Firmware, "mmio, irq, dma, ioports, firmware")]
    public void CapabilitiesAreWrittenAndReadBack(DriverResources resources, string text)
    {
        var manifest = new DriverManifest { Name = "d", Version = "1.0.0", Abi = "1.0", Capabilities = resources };
        manifest.Architectures.Add("x64");
        manifest.Matches.Add("acpi:PNP0C0A");
        Assert.Contains($"capabilities = {text}\n", manifest.Write());
        Assert.True(DriverManifest.TryParse(manifest.Write(), out var read, out var error), error);
        Assert.Equal(resources, read.Capabilities);
    }

    [Fact]
    public void RequiresAMatchKeyAndBoundsTheText()
    {
        var noMatch = string.Join("\n", Valid.Split('\n').Where(l => !l.TrimStart().StartsWith("match", StringComparison.Ordinal)));
        Assert.False(DriverManifest.TryParse(noMatch, out _, out var error));
        Assert.Equal("no match key", error);

        var huge = Valid + "\n" + new string(';', DriverManifest.MaxBytes);
        Assert.False(DriverManifest.TryParse(huge, out _, out error));
        Assert.Contains("longer than", error);

        var many = Valid + string.Concat(Enumerable.Range(0, DriverManifest.MaxMatches).Select(i => $"\nmatch = pci:0000:{i:x4}"));
        Assert.False(DriverManifest.TryParse(many, out _, out error));
        Assert.Contains("match keys", error);
    }

    [Fact]
    public void AFileSystemDriverMatchesOnlyFormats()
    {
        var text = "name = fat32\nversion = 1.0.0\nabi = 1.0\nkind = filesystem\narch = x64\nmatch = fs:fat32\n";
        Assert.True(DriverManifest.TryParse(text, out var manifest, out var error), error);
        Assert.Equal(DriverKind.FileSystem, manifest.Kind);
        Assert.False(DriverManifest.TryParse(text + "match = pci:1af4:1042\n", out _, out _));
        Assert.True(DriverManifest.TryParse(text + "match = fs-type:0c\n", out _, out error), error);
        Assert.False(DriverManifest.TryParse(Valid + "\nmatch = fs-type:0c\n", out _, out _));
    }

    /// <summary>A partition's type (#75): a GUID or two digits, in the one spelling FileSystem reports.</summary>
    [Theory]
    [InlineData("fs-type:0fc63daf-8483-4772-8e79-3d69d8477de4", true)]
    [InlineData("fs-type:83", true)]
    [InlineData("fs-type:0FC63DAF-8483-4772-8E79-3D69D8477DE4", false)]
    [InlineData("fs-type:0fc63daf08483-4772-8e79-3d69d8477de4", false)]
    [InlineData("fs-type:0fc63daf-8483-4772-8e79-3d69d8477de", false)]
    [InlineData("fs-type:8g", false)]
    [InlineData("fs-type:", false)]
    public void PartitionTypesAreMatchKeys(string key, bool isValid) => Assert.Equal(isValid, DriverManifest.IsValidMatch(key));

    [Theory]
    [InlineData("1.0", true)]
    [InlineData("0.9", false)]
    [InlineData("2.0", false)]
    [InlineData("1.1", false)]
    [InlineData("1", false)]
    [InlineData("01.0", false)]
    [InlineData("", false)]
    public void TheAbiCheckTakesTheSameMajorAndNoNewerMinor(string abi, bool accepted)
    {
        Assert.Equal("1.0", DriverAbi.Current);
        Assert.Equal(accepted, DriverAbi.Accepts(abi));
    }

    // Valid with the line for the same key replaced.
    private static string Replace(string text, string line)
    {
        var key = line.Split('=')[0].Trim();
        var lines = text.Split('\n').ToList();
        var index = lines.FindIndex(l => l.TrimStart().StartsWith(key + " ", StringComparison.Ordinal) || l.TrimStart().StartsWith(key + "=", StringComparison.Ordinal));
        if (index < 0)
            lines.Add(line);
        else
            lines[index] = line;
        return string.Join("\n", lines);
    }
}
