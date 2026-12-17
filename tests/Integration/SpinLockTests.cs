using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The spinlock on one CPU (src/Kernel/Core/Boot/LockScenarios.cs, #27): interrupt masking and restore,
/// TryAcquire, the tick held off while the lock is held, and AcquireMasked panicking with interrupts on.
/// Several CPUs contending arrive with SMP (#24).
/// </summary>
public sealed class SpinLockTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheLockMasksInterruptsWhileHeldAndRestoresThem(string arch)
    {
        var (lines, result) = await BootAsync(arch, "spinlock");

        Assert.True(SerialOutput.HasLine(lines, "spinlock: masks and restores interrupts; try-acquire fails while held"),
            $"{arch}: the interrupt-state checks did not pass.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "spinlock: 0 ticks while held for 35 ms, [1-9][0-9]* after release"),
            $"{arch}: the tick was not held off by the lock.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AcquireMaskedPanicsWhenInterruptsAreEnabled(string arch)
    {
        var (lines, result) = await BootAsync(arch, "spinlock-unmasked");

        Assert.True(SerialOutput.HasLine(lines, "panic: spinlock taken with interrupts enabled"), $"{arch}: no panic.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.FailureExitCode, $"{arch}: expected exit {Qemu.FailureExitCode}.\n{result.Transcript}");
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> BootAsync(string arch, string scenario)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: scenario);
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result);
    }
}
