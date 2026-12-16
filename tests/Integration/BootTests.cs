using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

public sealed class BootTests
{
    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    public async Task TheTestImageBootsPrintsTheGreetingAndEndsQemu(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch);

        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);

        Assert.False(result.TimedOut, $"{arch} did not finish booting within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(result.StandardOutput.Contains("Hello from C#", StringComparison.Ordinal),
            $"{arch} serial output has no greeting.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode,
            $"{arch}: expected QEMU exit status {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
