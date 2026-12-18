using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Generated IPC (#46) on every architecture with 4 CPUs: a client and a server talk only through the proxy and dispatcher
/// the IPC generator wrote, with every kind of argument, refusals, a passed capability and a dead server.
/// </summary>
public sealed class GeneratedIpcTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task GeneratedProxiesAndDispatchersCarryEveryArgumentKind(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: CapabilityTests.FourCpus, scenario: "user-ipc-generated");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch} user-ipc-generated did not finish.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        Assert.True(SerialOutput.HasLine(lines, "user kernel-tests: ipcgen-client: every argument kind round-tripped, failures were reported, and a dead server gave PeerDied"),
            $"{arch}: the client failed.\n{result.Transcript}");
        Assert.True(SerialOutput.HasLine(lines, "user-ipc-generated: the client and the generated server both ended cleanly"), $"{arch}: user-ipc-generated failed.\n{result.Transcript}");
        Assert.False(SerialOutput.HasLine(lines, "panic: .*"), $"{arch}: the kernel panicked.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
    }
}
