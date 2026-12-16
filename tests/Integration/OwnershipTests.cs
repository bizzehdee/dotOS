using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Page ownership (plan P4, src/Kernel/Core/Boot/OwnershipScenarios.cs): owners follow frames, freed
/// frames come back zeroed, Map refuses write+execute, and freeing a frame of the kernel image, which is
/// not RAM the allocator manages, panics.
/// </summary>
public sealed class OwnershipTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task OwnersAreTrackedFreedFramesAreZeroedAndWriteExecuteIsRefused(string arch)
    {
        var (lines, result) = await BootAsync(arch, "ownership");

        Assert.True(SerialOutput.HasLine(lines, "ownership: owners tracked, frames zeroed on free, write\\+execute refused"),
            $"{arch}: no ownership result.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FreeingAFrameThatIsNotManagedRamPanics(string arch)
    {
        var (lines, result) = await BootAsync(arch, "free-reserved");

        Assert.True(SerialOutput.HasLine(lines, "panic: freed a frame that is not RAM the allocator manages"),
            $"{arch}: no panic for the reserved frame.\n{result.Transcript}");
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
