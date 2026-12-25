using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The user-mode garbage collector (#43) on every architecture with 4 CPUs: every kind of root keeps its objects and the
/// unreachable are freed (<c>user-gc</c>, twice, with no frames leaked); and the stress test, four threads allocating
/// millions of short-lived objects and keeping bounded linked structures, for 30 s in every run and for 10 minutes with
/// <c>DK_GC_LONG=1</c> (decided 2026-12-18): every structure must hold and the heap stay the same size.
/// </summary>
public sealed class GcTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task EveryKindOfRootKeepsItsObjectsAndTheUnreachableAreFreed(string arch)
    {
        var (lines, result) = await RunAsync(arch, "user-gc", Qemu.BootTimeout);
        Assert.Equal(2, lines.Count(line => line.Contains(
            "user kernel-tests: gc: every kind of root kept its objects, and unreachable small and large objects were freed", StringComparison.Ordinal)));
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: gc: garbage made room for a page buffer and a thread"), $"{arch}: no room was made.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-gc: free frames equal after both rounds"), $"{arch}: user-gc did not report success.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheHeapStaysTheSameSizeUnderStress(string arch) =>
        await StressAsync(arch, "user-gc-stress", TimeSpan.FromSeconds(30) + Qemu.BootTimeout);

    /// <summary>M8's exit criterion: the stress test for 10 minutes, opt-in (<c>DK_GC_LONG=1</c>).</summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheHeapStaysTheSameSizeForTenMinutes(string arch)
    {
        if (Environment.GetEnvironmentVariable("DK_GC_LONG") != "1")
            Assert.Skip("the 10-minute GC stress run is opt-in: set DK_GC_LONG=1");
        await StressAsync(arch, "user-gc-stress-long", TimeSpan.FromMinutes(10) + Qemu.BootTimeout);
    }

    private static async Task StressAsync(string arch, string scenario, TimeSpan timeout)
    {
        var (lines, result) = await RunAsync(arch, scenario, timeout);
        foreach (var report in lines.Where(line => line.StartsWith("user kernel-tests: gc-stress: ", StringComparison.Ordinal)))
            TestContext.Current.SendDiagnosticMessage($"{arch}: {report}");
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: gc-stress: every structure held, and the heap stayed the same size"),
            $"{arch}: {scenario} did not report success.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "kernel-tests: gc-stress held for its whole run"), $"{arch}: {scenario} failed.\n{result.Transcript}");
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result)> RunAsync(string arch, string scenario, TimeSpan timeout)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: scenario);
        var result = await qemu.WaitAsync(timeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish within {timeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        return (lines, result);
    }
}
