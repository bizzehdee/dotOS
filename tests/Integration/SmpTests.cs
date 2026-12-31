using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Every CPU started and at work (src/Kernel/Core/Boot/SmpScenarios.cs, #24): with 4 and with 8 virtual
/// CPUs (4 cores × 2 threads), and with each interrupt controller and IPI mechanism, every CPU comes online;
/// two threads per CPU increment one counter under one spinlock without losing an increment and between them
/// run on every CPU; every other CPU answers an IPI; and a page remapped from frame A to frame B reads as B
/// on every CPU (the TLB shootdown). A panic on another CPU ends the boot with that CPU's report.
/// </summary>
public sealed class SmpTests
{
    private static readonly string[] FourCpus = ["-smp", "4"];
    private static readonly string[] EightCpus = ["-smp", "8,sockets=1,cores=4,threads=2"];

    public static TheoryData<string, string[], int, string> Machines => new()
    {
        { "x64", FourCpus, 4, "x2APIC ICR" },
        { "x64", EightCpus, 8, "x2APIC ICR" },
        { "x64", [.. FourCpus, "-cpu", "max,-x2apic"], 4, "xAPIC ICR" },
        { "arm64", FourCpus, 4, "GICv3 SGI" },
        { "arm64", EightCpus, 8, "GICv3 SGI" },
        { "arm64", [.. FourCpus, "-machine", "virt,gic-version=2"], 4, "GICv2 SGI" },
        { "arm64", [.. FourCpus, "-machine", "virt,acpi=off"], 4, "GICv3 SGI" },
        { "arm64", [.. FourCpus, "-machine", "virt,gic-version=2,acpi=off"], 4, "GICv2 SGI" },
        { "riscv64", FourCpus, 4, "SBI IPI" },
        { "riscv64", EightCpus, 8, "SBI IPI" },
        { "riscv64", [.. FourCpus, "-machine", "virt,acpi=off,aia=aplic"], 4, "SBI IPI" },
        { "riscv64", [.. FourCpus, "-machine", "virt,acpi=off,aia=aplic-imsic"], 4, "IMSIC" },
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task EveryCpuStartsSharesALockAnswersIpisAndDropsStaleTlbEntries(string arch, string[] qemuArguments, int cpus, string ipis)
    {
        var (lines, result) = await BootAsync(arch, "smp", qemuArguments);
        var machine = $"{arch} with {string.Join(' ', qemuArguments)}";
        var all = cpus == 8 ? "0xff" : "0xf";

        Assert.True(SerialOutput.HasLine(lines, $"smp: {cpus} CPUs reported, IPIs through {ipis}"), $"{machine}: wrong CPU count or IPI mechanism.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, $"smp: {cpus} CPUs online"), $"{machine}: not every CPU came online.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, @"smp: [0-9]+ threads, ([0-9]+) of \1 increments under one lock"), $"{machine}: increments were lost.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, $"smp: threads ran on CPUs {all} of {all}"), $"{machine}: a CPU ran no thread.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, $"smp: {cpus - 1} IPIs sent and answered"), $"{machine}: not every IPI was answered.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, @"smp: TLB shootdown reached every CPU \([0-9]+ requests so far\)"), $"{machine}: a CPU kept a stale TLB entry.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, $"smp: {cpus * 4} threads were done with their shootdowns"), $"{machine}: the shootdowns did not end.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{machine}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task APanicOnAnotherCpuEndsTheBootWithThatCpusReport(string arch)
    {
        var (lines, result) = await BootAsync(arch, "smp-panic", FourCpus);

        Assert.True(SerialOutput.HasLine(lines, "panic: smp-panic: panic on another CPU"), $"{arch}: no panic.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "  on CPU [0-9]+"), $"{arch}: the report does not name the CPU.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, Backtrace.Frame("DotKernel_Kernel_DotKernel_Core_Smp_Ipi__Handle")),
            $"{arch}: the backtrace is not the other CPU's IPI handler.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.FailureExitCode, $"{arch}: expected exit {Qemu.FailureExitCode}.\n{result.Transcript}");
    }

    public static TheoryData<string, string[]> MachinesThatStopCpus => new()
    {
        { "x64", FourCpus },
        { "x64", [.. FourCpus, "-cpu", "max,-x2apic"] },
        { "arm64", FourCpus },
        { "arm64", [.. FourCpus, "-machine", "virt,gic-version=2,acpi=off"] },
        // The kernel runs at EL2, and at EL1 below an EL2 at which PSCI starts each CPU.
        { "arm64", [.. FourCpus, "-machine", "virt,virtualization=on", "-cpu", "max"] },
        { "arm64", [.. FourCpus, "-machine", "virt,virtualization=on"] },
        { "riscv64", FourCpus },
        { "riscv64", [.. FourCpus, "-machine", "virt,acpi=off,aia=aplic-imsic"] },
    };

    /// <summary>CpuHotPlugScenarios (#101): 100 times CPUs stop and start again while threads compute, sleep and shoot down TLB entries.</summary>
    [Theory]
    [MemberData(nameof(MachinesThatStopCpus))]
    public async Task CpusStopAndStartAgainUnderLoad(string arch, string[] qemuArguments)
    {
        var (lines, result) = await BootAsync(arch, "cpu-hot-plug", qemuArguments);
        var machine = $"{arch} with {string.Join(' ', qemuArguments)}";
        foreach (var expected in (string[])
        [
            "cpu-hot-plug: what cannot be is refused, as for CPU [0-3], which booted",
            "cpu-hot-plug: 100 times off and on, threads seen on a stopped CPU: 0, late sleepers: 0",
            "cpu-hot-plug: the thread of one CPU ran [1-9][0-9]* times on others while that was off",
        ])
        {
            Assert.True(SerialOutput.HasLine(lines, expected), $"{machine}: no line '{expected}'.\n{result.Transcript}");
        }

        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{machine}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    /// <summary>IdleStateScenarios (#102): CPUs that wait in a deeper state wake for their timer and for each other.</summary>
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task CpusWakeFromADeeperState(string arch)
    {
        var (lines, result) = await BootAsync(arch, "idle-states", CapabilityTests.FourCpus);
        foreach (var expected in (string[])
        [
            "power: idle CPUs wait by (hlt|wfi); speed by the firmware",
            "idle-states: late sleepers: 0, threads that ran: 100, deep waits: enough",
            "idle-states: none for performance",
        ])
        {
            Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
        }

        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> BootAsync(string arch, string scenario, string[] qemuArguments)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: qemuArguments, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result);
    }
}
