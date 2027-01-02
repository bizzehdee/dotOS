using System.Formats.Tar;
using System.Text.RegularExpressions;
using DotOS.Drivers;
using DotOS.Tests.Integration.Infrastructure;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The driver package format (#50) as build.sh produces it: the boot-start drivers land in each architecture's initrd as drivers/&lt;name&gt;/, each with a signature that binds the ELF and the
/// manifest and verifies with the build key; so do the Device subsystem's refusal fixtures (#51), checked by DeviceTests. The test driver's manifest, written from its attributes, parses and names
/// that architecture and the current driver ABI.
/// </summary>
public sealed class DriverPackageTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dk-driver-package-" + Guid.NewGuid().ToString("N"));

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    public DriverPackageTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>Only the images of the tests have the tests' programs (#265): they take memory, and a test driver takes the device of somebody who writes one.</summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AnOrdinaryInitrdHasNoProgramOfTheTests(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var ordinary = await MembersAsync("initrd.tar");
        var all = await MembersAsync("initrd-test.tar");
        Assert.Contains("init", ordinary);
        Assert.Contains("greeter-app", ordinary);
        Assert.Empty(ordinary.Except(all));

        // Each directory of tests/UserPrograms has a project whose program has the name that build.sh gives.
        var build = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.RepositoryRoot, "build", "build.sh"), TestContext.Current.CancellationToken);
        var programs = Regex.Matches(build, "([a-z0-9-]+)=tests/UserPrograms/").Select(match => match.Groups[1].Value).Where(name => name != "package-app").ToArray();
        Assert.NotEmpty(programs);
        foreach (var program in programs)
        {
            Assert.Contains(all, IsOf);
            Assert.DoesNotContain(ordinary, IsOf);

            bool IsOf(string member) => member == program || member.StartsWith($"drivers/{program}/", StringComparison.Ordinal);
        }

        Assert.DoesNotContain(ordinary, member => member.Contains("fixture-", StringComparison.Ordinal));

        async Task<List<string>> MembersAsync(string archive)
        {
            var names = new List<string>();
            await using var initrd = File.OpenRead(Path.Combine(RepositoryLayout.OutDirectory, arch, archive));
            var reader = new TarReader(initrd);
            while (await reader.GetNextEntryAsync(cancellationToken: TestContext.Current.CancellationToken) is { } entry)
                names.Add(entry.Name);
            return names;
        }
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheTestDriversPackageIsInTheInitrdAndSigned(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var members = new Dictionary<string, string>();
        await using (var initrd = File.OpenRead(Path.Combine(RepositoryLayout.OutDirectory, arch, "initrd-test.tar")))
        {
            var reader = new TarReader(initrd);
            while (await reader.GetNextEntryAsync(cancellationToken: TestContext.Current.CancellationToken) is { } entry)
            {
                if (!entry.Name.StartsWith("drivers/", StringComparison.Ordinal))
                    continue;
                var path = Path.Combine(_directory, entry.Name.Replace('/', '_'));
                await entry.ExtractToFileAsync(path, overwrite: false, TestContext.Current.CancellationToken);
                members[entry.Name] = path;
            }
        }

        // Every package, the Device subsystem's refusal fixtures (#51) among them, has its three files.
        // What reaches the disk, also a USB one (#136), the console, and the tests' own (#80); and the pins of a Raspberry Pi, which may have no disk (#131).
        string[] packages = ["ahci", "bcm-gpio", "bcm-sdhost", "boot-clock", "boot-framebuffer", "dt-platform", "dwc2", "edu-driver", "fat32", "fixture-abi", "fixture-arch", "fixture-tampered",
            "intx-driver", "nvme", "pci", "pl011", "ps2", "ram-fs", "test-driver", "test-fs", "uart16550", "usb-hub", "usb-storage", "virtio-blk", "xhci"];
        // Some are for what other machines do not have, and would only take memory (#136).
        string[] others = arch switch
        {
            "x64" => ["bcm-gpio", "bcm-sdhost", "dt-platform", "dwc2", "pl011"],
            "riscv64" => ["bcm-gpio", "bcm-sdhost", "dwc2", "pl011"],
            _ => [],
        };
        packages = [.. packages.Except(others)];
        var everyFile = packages.SelectMany(name => new[] { $"drivers/{name}/driver.elf", $"drivers/{name}/driver.elf.sig", $"drivers/{name}/driver.manifest" });
        Assert.Equal(everyFile.ToArray(), members.Keys.Order(StringComparer.Ordinal).ToArray());
        packages = [.. packages.Where(name => !name.StartsWith("fixture-", StringComparison.Ordinal))];

        // All others are for the disk, with the same three files in an archive each.
        string[] onDisk = ["acpi-ac", "acpi-battery", "acpi-button", "acpi-events", "acpi-thermal", "cmos-rtc", "e1000e", "goldfish-rtc", "microchip-net", "pl031-rtc", "usb-hid", "usb-net", "virtio-console", "virtio-net"];
        var archives = Directory.GetFiles(Path.Combine(RepositoryLayout.OutDirectory, arch, "drivers"));
        Assert.Equal(onDisk, archives.Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal));
        foreach (var archive in archives)
        {
            await using var driver = File.OpenRead(archive);
            var reader = new TarReader(driver);
            while (await reader.GetNextEntryAsync(cancellationToken: TestContext.Current.CancellationToken) is { } entry)
            {
                var path = Path.Combine(_directory, entry.Name.Replace('/', '_'));
                await entry.ExtractToFileAsync(path, overwrite: false, TestContext.Current.CancellationToken);
                members.Add(entry.Name, path);
            }
        }

        packages = [.. packages, .. onDisk];

        var publicKey = File.ReadAllText(Path.Combine(RepositoryLayout.OutDirectory, arch, "user", "dotos-build.pub"));
        foreach (var name in packages)
        {
            var elf = members[$"drivers/{name}/driver.elf"];
            var signature = File.ReadAllText(members[$"drivers/{name}/driver.elf.sig"]);
            Assert.Null(Signer.VerificationFailure(elf, signature, publicKey, members[$"drivers/{name}/driver.manifest"]));
            Assert.NotNull(Signer.VerificationFailure(elf, signature, publicKey));
        }

        string[] expected = ["drivers/test-driver/driver.elf", "drivers/test-driver/driver.elf.sig", "drivers/test-driver/driver.manifest"];

        Assert.True(DriverManifest.TryParse(File.ReadAllText(members[expected[2]]), out var manifest, out var error), error);
        Assert.Equal("test-driver", manifest.Name);
        Assert.Equal([arch], manifest.Architectures);
        Assert.True(DriverAbi.Accepts(manifest.Abi), $"{arch}: ABI {manifest.Abi}");
        Assert.True(manifest.BootStart);
        Assert.Contains("dt:dotos,test-device", manifest.Matches);
    }
}
