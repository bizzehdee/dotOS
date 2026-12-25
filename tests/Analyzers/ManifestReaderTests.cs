using DotKernel.Tools.DriverManifest;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>
/// dk-manifest's reader (#50): a compiled driver's attributes become the manifest, read as metadata; a driver it cannot
/// describe, or that the Device subsystem would refuse, gets no manifest.
/// </summary>
public sealed class ManifestReaderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dk-manifest-" + Guid.NewGuid().ToString("N"));

    public ManifestReaderTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void EveryAttributeReachesTheManifest()
    {
        var driver = Compile("""
            using DotKernel.Drivers;
            namespace Contracts { public interface IBlockDevice { } }
            [Driver("virtio-blk", Version = "1.2.0", Kind = DriverKind.Device, Instances = DriverInstances.PerDevice)]
            [Provides(typeof(Contracts.IBlockDevice))]
            [MatchPci(0x1AF4, 0x1042)]
            [MatchPciClass(0x01, 0x08, 0x02)]
            [MatchUsb(0x046D, 0xC52B)]
            [MatchUsbClass(0x03, 0x01, 0x01)]
            [MatchAcpi("PNP0303")]
            [MatchDeviceTree("arm,pl011")]
            [BootStart]
            [Requires(DriverResources.Mmio | DriverResources.Irq | DriverResources.Dma)]
            [Feeds(DriverFeeds.Console | DriverFeeds.Time)]
            [Setting("queue_depth", SettingKind.Int, "64")]
            [Setting("cache", SettingKind.Bool, "true")]
            sealed class VirtioBlk { }
            """);

        Assert.True(ManifestReader.TryRead(driver, ["x64", "riscv64"], out var manifest, out var error), error);
        Assert.Equal("""
            name = virtio-blk
            version = 1.2.0
            abi = 1.0
            kind = device
            instances = per-device
            arch = x64, riscv64
            interfaces = IBlockDevice
            boot_start = true
            match = pci:1af4:1042
            match = pci-class:01:08:02
            match = usb:046d:c52b
            match = usb-class:03:01:01
            match = acpi:PNP0303
            match = dt:arm,pl011
            capabilities = mmio, irq, dma
            feeds = time, console
            config.queue_depth = int 64
            config.cache = bool true

            """.Replace("\r\n", "\n"), manifest.Write());
    }

    [Theory]
    [InlineData("sealed class D { }", "no class is marked [Driver]")]
    [InlineData("[Driver(\"a\")] [MatchPci(1, 2)] sealed class A { } [Driver(\"b\")] [MatchPci(1, 3)] sealed class B { }", "two classes are marked [Driver]")]
    [InlineData("[MatchPci(1, 2)] sealed class D { }", "has driver attributes but no [Driver]")]
    [InlineData("[Driver(\"d\")] sealed class D { }", "no match key")]
    [InlineData("[Driver(\"d\", Kind = DriverKind.FileSystem)] [MatchPci(1, 2)] sealed class D { }", "the wrong kind")]
    [InlineData("[Driver(\"Bad Name\")] [MatchPci(1, 2)] sealed class D { }", "a bad name")]
    [InlineData("[Driver(\"d\")] [MatchPci(1, 2)] [Feeds((DriverFeeds)8)] sealed class D { }", "[Feeds] names a subsystem that does not exist")]
    public void RefusesWhatItCannotDescribe(string code, string expected)
    {
        var driver = Compile("using DotKernel.Drivers; " + code);
        Assert.False(ManifestReader.TryRead(driver, ["x64"], out _, out var error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public void AFileSystemDriverNamesItsFormatsAndPartitionTypes()
    {
        var driver = Compile("using DotKernel.Drivers; [Driver(\"d\", Kind = DriverKind.FileSystem)] [MatchFileSystem(\"fat32\")] [MatchVolumeType(\"0c\")] sealed class D { }");
        Assert.True(ManifestReader.TryRead(driver, ["x64"], out var manifest, out var error), error);
        Assert.Contains("match = fs:fat32\nmatch = fs-type:0c\n", manifest.Write());
    }

    // The driver compiled to a DLL beside the test, against the driver attributes' own source.
    private string Compile(string code)
    {
        var root = DriverAttributeAnalyzerTests.RepositoryRoot();
        var trees = new[] { code, File.ReadAllText(Path.Combine(root, "src/User/Sdk.Drivers/DriverAttributes.cs")) }
            .Select(source => CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview)));
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("driver", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".dll");
        var result = compilation.Emit(path);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return path;
    }
}
