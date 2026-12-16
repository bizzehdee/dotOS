using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The map-stress scenario maps thousands of fresh frames into the kernel's own page tables, as 4 KiB
/// pages and one 2 MiB page, checks each mapping both ways, unmaps it all, and checks that every frame,
/// page tables included, came back (src/Kernel/Core/Boot/MapStress.cs).
/// </summary>
public sealed class MapStressTests
{
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task PagesAreMappedCheckedAndUnmappedWithoutLeaks(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, scenario: "map-stress");

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var lines = SerialOutput.Lines(result.StandardOutput);

        Assert.False(result.TimedOut, $"{arch} map-stress did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "map stress: [0-9]+ pages mapped and unmapped"),
            $"{arch}: no map stress result.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode,
            $"{arch}: expected QEMU exit status {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
