using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Hardware access from user mode (#54), with QEMU's edu test device on the PCI bus and 4 CPUs. The kernel finds the
/// PCI configuration window and starts kernel-tests with the hardware root capability. kernel-tests finds edu, carves
/// and maps its registers, checks them, has edu copy a pattern through a DMA buffer and back, and takes three MSIs as
/// notifications where the interrupt controller has them. Then it checks that RAM, the kernel's own registers, a range
/// already carved, and carving without the root are refused. Every interrupt controller with MSIs is covered: x64's
/// local APIC, arm64's GICv3 ITS and GICv2m frame, and riscv64's IMSIC. riscv64's PLIC, which has none, is covered too.
/// A mapping lasts only while the capability it was made through does: closing it unmaps the region, and a thread reading
/// the registers on another CPU at that moment faults at once. The registers must never be read after the close returns.
/// The process may also end by the fault from a later switch, so a fault alone does not show the close was prompt.
/// </summary>
public sealed class HardwareTests
{
    // edu's DMA engine reaches only 28 bits of address unless told otherwise; DMA buffers may lie anywhere.
    private static readonly string[] Edu = ["-device", "edu,dma_mask=0xffffffffffffffff"];

    public static TheoryData<string, string, string[], string> Machines => new()
    {
        { "x64", "local APIC", [], "msi" },
        { "arm64", "GICv3 ITS", [], "msi" },
        { "arm64", "GICv2m", ["-machine", "virt,gic-version=2"], "msi" },
        { "riscv64", "IMSIC", ["-machine", "virt,aia=aplic-imsic"], "msi" },
        { "riscv64", "PLIC", [], "no-msi" },
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task ADriverReachesItsDeviceAndNothingElse(string arch, string controller, string[] machine, string msi)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. CapabilityTests.FourCpus, .. machine, .. Edu], scenario: "hardware");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var what = $"{arch} ({controller})";
        Assert.False(result.TimedOut, $"{what} hardware did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(SerialOutput.HasLine(lines, "hardware: ECAM at 0x[0-9a-f]{16}"), $"{what}: no PCI configuration window.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: hardware: edu found, its registers mapped and working"),
            $"{what}: edu's registers were not reached.\n{result.Transcript}");
        var interrupts = msi == "msi"
            ? "user kernel-tests: hardware: three MSIs from edu arrived as notifications"
            : "user kernel-tests: hardware: no MSIs on this interrupt controller, as expected";
        Assert.True(SerialOutput.HasLine(lines, interrupts), $"{what}: MSIs were not as expected.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: hardware: edu copied a pattern through DMA and back"),
            $"{what}: DMA failed.\n{result.Transcript}");
        // What firmware's code may reach (#63). An address nobody answers at: QEMU's x64 gives all ones for one, the others a fault.
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: hardware: regions keep firmware's code from RAM, the kernel's registers and a driver's"),
            $"{what}: a region reached what it must not.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, arch == "x64"
            ? "user kernel-tests: hardware: regions reach shared ports but not the kernel's or the legacy DMA's"
            : "user kernel-tests: hardware: an address no device answers at gave an error"), $"{what}: ports, or a bad address.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, arch == "riscv64"
            ? "user kernel-tests: hardware: no MCFG, so no PCI configuration regions"
            : "user kernel-tests: hardware: regions share edu's configuration space but not where it is in memory"),
            $"{what}: PCI configuration regions.\n{result.Transcript}");
        // Only x64 has the interrupt (#66).
        Assert.True(SerialOutput.HasLine(lines, arch == "x64"
            ? "user kernel-tests: hardware: the ACPI interrupt and the global lock can be had"
            : "user kernel-tests: hardware: no ACPI interrupt here"), $"{what}: the ACPI interrupt.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines,
            "user kernel-tests: hardware: RAM, kernel registers, a taken range and carving without the root were all refused"),
            $"{what}: a refusal failed.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: hardware: closing the capability a mapping was made through unmapped it"),
            $"{what}: closing a capability left its mapping.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "hardware: kernel-tests drove the device and ended cleanly"),
            $"{what}: kernel-tests did not end cleanly.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "hardware: a thread reading registers whose capability was closed was killed by the fault"),
            $"{what}: closing the capability did not take the registers away.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "user kernel-tests: hardware-withdrawn: the registers were still reachable"),
            $"{what}: the registers stayed reachable after their capability was closed.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{what}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{what}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    /// <summary>
    /// x64 I/O ports (#54): a process given the CMOS ports through the hardware root reads them from user mode; one
    /// that reads a port it was never given is killed by the fault; and one whose thread reads granted ports while
    /// another closes the capability they were opened through is killed at once, before the closing thread runs on.
    /// </summary>
    [Fact]
    public async Task APortIsReachableOnlyOnceGranted()
    {
        _ = RepositoryLayout.KernelImage("x64");
        await using var qemu = Qemu.StartTestImage("x64", qemuArguments: CapabilityTests.FourCpus, scenario: "user-ioports");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"x64 user-ioports did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: ioports: the CMOS ports were opened and read from user mode"),
            $"the granted ports were not read.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-ioports: a process reading a port it was never given was killed by the fault"),
            $"an ungranted port was read.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-ioports: a thread reading ports whose capability was closed was killed by the fault"),
            $"closing the capability did not close the ports.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "user kernel-tests: ioports-withdrawn: the ports were still open"),
            $"the ports stayed open after their capability was closed.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
