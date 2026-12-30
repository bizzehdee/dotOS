using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The driver SDK (#53) with QEMU's edu device and 4 CPUs. kernel-tests, started as Init is, plays the Device subsystem.
/// It carves edu's configuration page, its BAR0 and a DeviceGrant (and the CMOS ports on x64), and starts the safe,
/// signed edu-driver from the initrd with just those. edu-driver uses only DotOS.Drivers:
/// <list type="bullet">
/// <item>PciConfig and RegisterBlock reach edu;</item>
/// <item>an MSI from its grant arrives through Irq, times out when quiet, and a second MSI past the grant is refused;</item>
/// <item>a DmaBuffer goes to edu and back, and the grant's DMA limit holds;</item>
/// <item>on x64, a PortRegisterBlock reads the CMOS.</item>
/// </list>
/// Then a read past BAR0, a misaligned read and (x64) a port past the range must each end edu-driver before it carries on.
/// </summary>
public sealed class DriverSdkTests
{
    private static readonly string[] Edu = ["-device", "edu,dma_mask=0xffffffffffffffff"];

    public static TheoryData<string, string, string[], string, IommuKind> Machines => new()
    {
        { "x64", "local APIC", [], "msi", IommuKind.None },
        { "arm64", "GICv3 ITS", [], "msi", IommuKind.None },
        { "arm64", "GICv2m", ["-machine", "virt,gic-version=2"], "msi", IommuKind.None },
        { "riscv64", "IMSIC", ["-machine", "virt,aia=aplic-imsic"], "msi", IommuKind.None },
        { "riscv64", "PLIC", [], "no-msi", IommuKind.None },
        { "x64", "local APIC", [], "msi", IommuKind.Usual },
        { "x64", "local APIC", [], "msi", IommuKind.Amd },
        { "arm64", "GICv3 ITS", [], "msi", IommuKind.Usual },
        { "arm64", "GICv2m", ["-machine", "virt,gic-version=2"], "msi", IommuKind.Usual },
        { "riscv64", "IMSIC", ["-machine", "virt,aia=aplic-imsic"], "msi", IommuKind.Usual },
        { "riscv64", "PLIC", [], "no-msi", IommuKind.Usual },
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task ASafeDriverDrivesItsDeviceThroughTheSdk(string arch, string controller, string[] machine, string msi, IommuKind iommu)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. machine, .. Edu], scenario: "driver-sdk", iommu: iommu);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var what = $"{arch} ({controller}{(iommu != IommuKind.None ? $", IOMMU {iommu}" : "")})";
        Assert.False(result.TimedOut, $"{what} driver-sdk did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(SerialOutput.HasLine(lines, "user edu-driver: PciConfig and RegisterBlock reached edu"),
            $"{what}: the SDK did not reach edu.\n{result.Transcript}");
        var interrupts = msi == "msi"
            ? "user edu-driver: an MSI from the grant arrived three times, timed out when quiet, and a second was refused"
            : "user edu-driver: no MSIs on this interrupt controller, as expected";
        Assert.True(SerialOutput.HasLine(lines, interrupts), $"{what}: Irq was not as expected.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user edu-driver: a DmaBuffer went to edu and back, and the grant's DMA limit held"),
            $"{what}: DmaBuffer failed.\n{result.Transcript}");
        Assert.Equal(arch == "x64", SerialOutput.HasLine(lines, "user edu-driver: a PortRegisterBlock read the CMOS"));
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: driver-sdk: edu-driver drove edu, and every bad access ended it"),
            $"{what}: a bad access did not end the driver.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "user edu-driver: carried on .*"),
            $"{what}: the driver carried on after a bad access.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{what}: the kernel panicked.\n{result.Transcript}");
        Iommu.AssertQuiet(what, iommu, result.StandardOutput);
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{what}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
