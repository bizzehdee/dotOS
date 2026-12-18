using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The kernel primitives for API subsystems (#41) on every architecture: a process catching its own null-pointer faults
/// through exception ports and resuming (M7's exit criterion), thread suspension and register state, and futexes.
/// </summary>
public sealed class ApiPrimitiveTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AProcessCatchesItsOwnNullPointerFaultThroughAnExceptionPortAndResumes(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-exception", "exception: two null-pointer faults caught through exception ports, and the thread resumed");

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ASuspendedThreadIsStoppedReadRedirectedAndResumed(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-suspend", "suspend: suspended, read, redirected and resumed; nested; a blocked thread read, and stopped on its way out");

    /// <summary>
    /// The suspension paths under load (#43, #119): three threads wait on futexes with short timeouts, wake each other and
    /// churn memory objects while a fourth suspends, reads and resumes them as fast as it can, for 10 s.
    /// </summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task SuspensionHoldsUpUnderFutexAndMemoryTraffic(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "user-suspend-stress");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-suspend-stress did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: suspend-stress: the kernel kept running"), $"{arch}: the stress program failed.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "kernel-tests: suspend-stress held for its whole run"), $"{arch}: the scenario failed.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    /// <summary>A process killed while it holds suspensions on its own threads is reclaimed cleanly, 20 times (#43).</summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AProcessKilledWhileSuspendingItsThreadsIsReclaimed(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "user-kill-suspended");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user-kill-suspended: 20 processes killed while suspending their own threads were reclaimed"),
            $"{arch}: user-kill-suspended failed.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FutexesWaitWakeAndTimeOut(string arch) =>
        await CapabilityTests.RunAsync(arch, "user-futex", "futex: woken, refused on a mismatch, timed out, and bad words refused");
}
