using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Kernel threads on one CPU (src/Kernel/Core/Boot/ThreadScenarios.cs, #23): a voluntary switch keeps
/// every callee-saved register and the FP rounding control; a preemption by the tick keeps every general
/// and FP/SIMD register; joined threads give back every stack frame; and a stack overflow panics, through
/// the double fault on x64 and the trap entry's guard check on arm64 and riscv64.
/// </summary>
public sealed class ThreadTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AVoluntarySwitchKeepsEveryCalleeSavedRegister(string arch)
    {
        var (lines, result) = await BootAsync(arch, "threads");

        Assert.True(SerialOutput.HasLine(lines, "threads: 4 threads, 200 yields each, every callee-saved register kept"),
            $"{arch}: the threads did not all keep their registers.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task APreemptionKeepsEveryRegister(string arch)
    {
        var (lines, result) = await BootAsync(arch, "preempt");

        Assert.True(SerialOutput.HasLine(lines, "preempt: 4 threads, each preempted at least [0-9]+ times, every register kept"),
            $"{arch}: the preempted threads did not all keep their registers.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AStackOverflowPanicsInsteadOfCorruptingMemory(string arch)
    {
        var (lines, result) = await BootAsync(arch, "stack-overflow");

        Assert.True(SerialOutput.HasLine(lines, "panic: kernel stack overflow"), $"{arch}: no stack-overflow panic.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, ".*DotKernel_Kernel_DotKernel_Core_Boot_ThreadScenarios__Recurse.*"),
            $"{arch}: the report does not name the recursing function.\n{result.Transcript}");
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
