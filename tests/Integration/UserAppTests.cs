using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>The in-tree sample app (#47) on every architecture: safe C#, signed, run with arguments, and ended cleanly.</summary>
public sealed class UserAppTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheSampleAppRunsAndEndsCleanly(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        Assert.True(File.Exists(Path.Combine(RepositoryLayout.OutDirectory, arch, "user", "hello-app.sig")), $"{arch}: hello-app was not signed");
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "user-app");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-app did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user hello-app: hello-app: hello from an app, 3 arguments, sorted: apple,fig,pear"),
            $"{arch}: hello-app did not greet.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-app: hello-app ran and ended cleanly"), $"{arch}: user-app failed.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
