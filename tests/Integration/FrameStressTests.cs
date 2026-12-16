using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The frame-stress scenario takes every free physical frame, gives them all back, takes and gives back
/// an aligned 2 MiB run, and checks the free count each time (src/Kernel/Core/Boot/FrameStress.cs).
/// </summary>
public sealed class FrameStressTests
{
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task EveryFrameIsAllocatedAndFreedWithoutLeaks(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "frame-stress");

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.False(result.TimedOut, $"{arch} frame-stress did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "frame stress: [1-9][0-9]{4,} frames allocated and freed"),
            $"{arch}: no frame stress result.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode,
            $"{arch}: expected QEMU exit status {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
