using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// M4's exit (src/Kernel/Core/Boot/InterruptScenarios.cs): a periodic tick from the one-shot timer, and
/// a serial receive interrupt through the platform's interrupt controller, for bytes the test types.
/// x64 runs the tick in x2APIC and xAPIC mode, and without an HPET, where the PM timer calibrates;
/// arm64 on GICv3 and GICv2, each described by ACPI and by the device tree, with the MSI controller each finds (the
/// ITS or the GICv2m frame, #54); riscv64 on the PLIC, the
/// APLIC in direct and in MSI mode (with the IMSIC), and with the SBI timer instead of Sstc.
/// </summary>
public sealed class InterruptTests
{
    private static readonly TimeSpan WaitingTimeout = TimeSpan.FromSeconds(90);

    [Theory]
    [InlineData("x64", null, "timer: .* calibrated against HPET")]
    [InlineData("x64", new[] { "-cpu", "max,-x2apic" }, "interrupts: xAPIC \\+ IOAPIC, .*")]
    [InlineData("x64", new[] { "-machine", "q35,hpet=off" }, "timer: .* calibrated against PM timer")]
    [InlineData("arm64", new[] { "-machine", "virt,gic-version=3" }, "interrupts: GICv3, [0-9]+ inputs, described by ACPI, MSIs through the ITS")]
    [InlineData("arm64", new[] { "-machine", "virt,gic-version=2" }, "interrupts: GICv2, [0-9]+ inputs, described by ACPI, MSIs through GICv2m")]
    [InlineData("arm64", new[] { "-machine", "virt,gic-version=3,acpi=off" }, "interrupts: GICv3, [0-9]+ inputs, described by the device tree, MSIs through the ITS")]
    [InlineData("arm64", new[] { "-machine", "virt,gic-version=2,acpi=off" }, "interrupts: GICv2, [0-9]+ inputs, described by the device tree, MSIs through GICv2m")]
    [InlineData("riscv64", null, "interrupts: PLIC, [0-9]+ inputs, S-mode context")]
    [InlineData("riscv64", new[] { "-cpu", "rv64,sstc=false" }, "timer: SBI .*")]
    [InlineData("riscv64", new[] { "-machine", "virt,acpi=off,aia=aplic" }, "interrupts: APLIC, [0-9]+ inputs, direct delivery")]
    [InlineData("riscv64", new[] { "-machine", "virt,acpi=off,aia=aplic-imsic" }, "interrupts: APLIC \\+ IMSIC, [0-9]+ inputs, MSI delivery")]
    public async Task TheTimerTicksEveryTenMilliseconds(string arch, string[]? qemuArguments, string expectedLine)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: qemuArguments, scenario: "tick");

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        var machine = qemuArguments is null ? arch : $"{arch} with {string.Join(' ', qemuArguments)}";
        Assert.False(result.TimedOut, $"{machine} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, expectedLine), $"{machine}: no line matches '{expectedLine}'.\n{result.Transcript}");
        for (var tick = 1; tick <= 10; tick++)
            Assert.True(SerialOutput.HasLine(lines, $"tick {tick} at [0-9]+ ms"), $"{machine}: tick {tick} was not logged.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "tick: 10 ticks in [0-9]+ ms"), $"{machine}: no tick summary.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{machine}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [InlineData("x64", null, "4")]
    [InlineData("arm64", new[] { "-machine", "virt,gic-version=3" }, "33")]
    [InlineData("arm64", new[] { "-machine", "virt,gic-version=2,acpi=off" }, "33")]
    [InlineData("riscv64", null, "10")]
    [InlineData("riscv64", new[] { "-machine", "virt,acpi=off,aia=aplic" }, "10")]
    [InlineData("riscv64", new[] { "-machine", "virt,acpi=off,aia=aplic-imsic" }, "10")]
    public async Task ASerialReceiveInterruptArrivesForEachTypedByte(string arch, string[]? qemuArguments, string irq)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: qemuArguments, scenario: "serial-receive", interactive: true);

        var waiting = await qemu.WaitForLineAsync("serial-receive: waiting", WaitingTimeout, cancellation);
        if (waiting)
            await qemu.WriteInputAsync("dk\n");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.True(waiting, $"{arch}: the kernel never waited for input.\n{result.Transcript}");
        Assert.False(result.TimedOut, $"{arch} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        foreach (var value in new[] { "0x64", "0x6b", "0x0a" })
        {
            Assert.True(SerialOutput.HasLine(lines, $"serial-receive: byte {value} on irq {irq}"),
                $"{arch}: byte {value} did not arrive on irq {irq}.\n{result.Transcript}");
        }

        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
