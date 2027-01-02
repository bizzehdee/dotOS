using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// What a program needs of the user runtime, in one that nothing optimised (#200): the same scenarios as for the ordinary build, on every architecture with 4 CPUs. The scenario in
/// the kernel decides whether the program did what it should.
/// </summary>
public sealed class DebugBuildTests
{
    public static TheoryData<string, string> Runs
    {
        get
        {
            var runs = new TheoryData<string, string>();
            foreach (var arch in new[] { "x64", "arm64", "riscv64" })
            {
                foreach (var scenario in new[] { "user-runtime", "user-bcl", "user-exceptions", "user-tasks", "user-gc" })
                    runs.Add(arch, scenario);
            }

            return runs;
        }
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public async Task TheRuntimeWorksWithoutOptimisation(string arch, string scenario)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: scenario + "-debug");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} {scenario} did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: this is a debug build"), $"{arch}: {scenario} ran another build.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: {scenario} failed.\n{result.Transcript}");
    }
}
