using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The kernel heap's scenarios (src/Kernel/Core/Boot/HeapScenarios.cs): objects, arrays and large
/// arrays allocated, checked and freed without leaks; a write past a large object faulting on its guard
/// page; and an object freed twice making the kernel panic.
/// </summary>
public sealed partial class HeapTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ObjectsAndArraysAreAllocatedCheckedAndFreedWithoutLeaks(string arch)
    {
        var (lines, result) = await BootAsync(arch, "heap-stress");

        Assert.True(SerialOutput.HasLine(lines, "heap stress: [1-9][0-9]{4,} objects allocated and freed"),
            $"{arch}: no heap stress result.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AWritePastALargeObjectFaultsOnItsGuardPage(string arch)
    {
        var (lines, result) = await BootAsync(arch, "heap-overrun");

        var guard = lines.Select(line => GuardLine().Match(line)).FirstOrDefault(match => match.Success);
        Assert.True(guard is not null, $"{arch}: the scenario did not report its guard page.\n{result.Transcript}");
        var address = guard!.Groups["address"].Value;
        Assert.True(SerialOutput.HasLine(lines, "panic: unhandled trap"), $"{arch}: no panic.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, $"  access: write of {address}, not mapped"),
            $"{arch}: the fault was not a write to the guard page {address}.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.FailureExitCode, $"{arch}: expected exit {Qemu.FailureExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FreeingAnObjectTwicePanics(string arch)
    {
        var (lines, result) = await BootAsync(arch, "heap-double-free");

        Assert.True(SerialOutput.HasLine(lines, "panic: object freed twice"), $"{arch}: no double-free panic.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, Backtrace.Frame("DotKernel_Kernel_DotKernel_Core_Boot_HeapScenarios__DoubleFree")),
            $"{arch}: the backtrace does not name the scenario.\n{result.Transcript}");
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

    [GeneratedRegex("^heap overrun: writing to the guard page at (?<address>0x[0-9a-f]{16})$")]
    private static partial Regex GuardLine();
}
