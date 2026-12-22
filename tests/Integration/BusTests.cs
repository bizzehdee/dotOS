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

    /// <summary>
    /// Firmware that names an Embedded Controller where none answers (#64): the ACPI subsystem says so and goes on. QEMU has no
    /// such controller, so a working one is tested on the host only.
    /// </summary>
    [Fact]
    public async Task AnEmbeddedControllerThatIsNotThereIsNotWaitedFor()
    {
        _ = RepositoryLayout.KernelImage("x64");
        var file = Path.Combine(Path.GetTempPath(), $"dk-ssdt-{Guid.NewGuid():N}.aml");
        await File.WriteAllBytesAsync(file, ControllerTable(), TestContext.Current.CancellationToken);
        try
        {
            await using var qemu = Qemu.StartTestImage("x64", qemuArguments: [.. CapabilityTests.FourCpus, .. Edu, "-acpitable", $"file={file}"], scenario: "buses");
            var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
            Assert.False(result.TimedOut, result.Transcript);
            var lines = SerialOutput.Lines(result.StandardOutput);
            Assert.Contains(@"user acpi: the embedded controller \DKEC does not answer", lines);
            // The firmware's own table and this one; the one problem is the HPET's.
            Assert.True(SerialOutput.HasLine(lines, "user acpi: loaded 2 tables, [1-9][0-9]* devices, 1 problems in [0-9]+ ms"), result.Transcript);
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, result.Transcript);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // SSDT { Device (\DKEC) { Name (_HID, EisaId ("PNP0C09"))  Name (_CRS, ResourceTemplate () { IO 0x62  IO 0x66 }) } }
    private static byte[] ControllerTable()
    {
        byte[] resources = [0x47, 1, 0x62, 0, 0x62, 0, 0, 1, 0x47, 1, 0x66, 0, 0x66, 0, 0, 1, 0x79, 0];
        byte[] body =
        [
            .. "\\DKEC"u8, 0x08, .. "_HID"u8, 0x0C, 0x41, 0xD0, 0x0C, 0x09,
            0x08, .. "_CRS"u8, 0x11, (byte)(resources.Length + 3), 0x0A, (byte)resources.Length, .. resources,
        ];
        byte[] table =
        [
            .. "SSDT"u8, 0, 0, 0, 0, 2, 0, .. "DKTEST"u8, .. "DKTESTEC"u8, 1, 0, 0, 0, .. "DKDK"u8, 1, 0, 0, 0,
            0x5B, 0x82, (byte)(body.Length + 1), .. body,
        ];
        table[4] = (byte)table.Length;
        table[9] = (byte)-table.Sum(value => value);
        return table;
    }
}
