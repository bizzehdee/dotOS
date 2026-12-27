using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The user runtime (#42) on every architecture with 4 CPUs: <c>Main(string[] args)</c>, the page heap, threads with
/// thread statics, joining, the futex lock and sleeping, twice with no frames leaked; then a thread's stack overflow, which
/// must hit its guard page and kill only its process.
/// </summary>
public sealed class UserRuntimeTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ProgramsGetArgumentsAHeapAndThreadsWithThreadStatics(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "user-runtime");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-runtime did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.Equal(2, lines.Count(line => line.Contains("user kernel-tests: runtime: arguments, heap, thread statics, join, lock and sleep work", StringComparison.Ordinal)));
        // Two rounds of ten from each of four threads.
        var whole = lines.Count(line => Regex.IsMatch(line, @"^user \S+: ([a-d])\1{511}$"));
        Assert.True(whole == 80, $"{arch}: {whole} of 80 long lines arrived whole.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-runtime: free frames equal after both rounds, and a thread's stack overflow killed its process"),
            $"{arch}: user-runtime did not report success.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
