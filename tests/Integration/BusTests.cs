using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The bus drivers (#52) with QEMU's edu device and 4 CPUs, with no test bus. Device makes the platform's root node from
/// the kernel's copy of the firmware tables, which starts acpi-platform (x64, arm64) or dt-platform (riscv64, arm64 without
/// ACPI). That reports the PCI host bridge, which starts pci, which enumerates the bus and reports edu, which edu-driver
/// drives; device-tests, a client only, opens a session to it. On x64, acpi-platform also reports the CMOS RTC and the
/// i8042 the FADT says exist. The ACPI subsystem (#62) runs beside them where there are ACPI tables, and only there: it
/// loads the firmware's whole namespace, with no hardware, so that only what reads a region fails.
/// </summary>
public sealed class BusTests
{
    private static readonly string[] Edu = ["-device", "edu,dma_mask=0xffffffffffffffff"];

    public static TheoryData<string, string, string[]> Machines => new()
    {
        { "x64", "acpi-platform", [] },
        { "arm64", "acpi-platform", [] },
        { "arm64", "dt-platform", ["-machine", "virt,gic-version=3,acpi=off"] },
        { "riscv64", "dt-platform", [] },
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task ThePlatformAndPciDriversFindEdu(string arch, string platform, string[] machine)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. machine, .. Edu], scenario: "buses");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var what = $"{arch} ({platform})";
        Assert.False(result.TimedOut, $"{what} buses did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        var expected = new List<string>
        {
            $"user device: started {platform} 0.1.0",
            "user device: started pci 0.1.0",
            "user pci: found [0-9]+ functions on buses [0-9]+-[0-9]+",
            "user pci: reported pci:1234:11e8 at [0-9]+:[0-9]+\\.[0-9]+",
            "user device: published edu-driver.0",
            "user device-tests: edu-driver drove edu, found through the platform driver and pci",
            "user init: device-tests exited with status 0",
            "init exited with status 0",
        };
        if (arch == "x64")
        {
            expected.Add("user acpi-platform: reported the CMOS RTC");
            expected.Add("user acpi-platform: reported the i8042");
        }

        if (platform == "acpi-platform")
        {
            expected.Add("user acpi: holds endpoint\\(receive\\) firmware-regions\\(read,write\\)");
            expected.Add("user acpi: loaded [1-9][0-9]* tables, [1-9][0-9]* devices, [0-9]+ problems in [0-9]+ ms");
            expected.Add("user init: acpi exited with status 0");
            // The kernel owns the HPET, so on q35 the _STA that reads it fails; every other method reaches its hardware (#63).
            string[] failed = arch == "x64" ? [@"\_SB_.HPET._STA at offset"] : [];
            Assert.Equal(failed.Length, lines.Count(line => line.StartsWith("user acpi: skipped", StringComparison.Ordinal)));
            Assert.All(failed, where => Assert.Contains(lines, line => line.StartsWith("user acpi: skipped " + where, StringComparison.Ordinal)
                && line.EndsWith(": the access was refused", StringComparison.Ordinal)));
        }
        else
        {
            Assert.DoesNotContain("user init: started acpi", lines);
        }

        foreach (var line in expected)
            Assert.True(SerialOutput.HasLine(lines, line), $"{what}: no line '{line}'.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{what}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{what}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
