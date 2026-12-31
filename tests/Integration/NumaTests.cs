using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The numa scenario (#103) on machines of QEMU's with several NUMA nodes: from the SRAT and the SLIT.
/// riscv64 has only a device tree, out of which the boot loader takes the memory nodes. QEMU has no difference in speed between them.
/// </summary>
public sealed class NumaTests
{
    private static readonly string[] TwoNodes =
    [
        "-smp", "4", "-object", "memory-backend-ram,id=m0,size=512M", "-object", "memory-backend-ram,id=m1,size=512M",
        "-numa", "node,nodeid=0,cpus=0-1,memdev=m0", "-numa", "node,nodeid=1,cpus=2-3,memdev=m1",
    ];

    // Node 0's nearest is 2, then 3, then 1; node 1's 3, then 2; and so on.
    private static readonly string[] FourNodes =
    [
        "-smp", "4",
        "-object", "memory-backend-ram,id=m0,size=256M", "-object", "memory-backend-ram,id=m1,size=256M",
        "-object", "memory-backend-ram,id=m2,size=256M", "-object", "memory-backend-ram,id=m3,size=256M",
        "-numa", "node,nodeid=0,cpus=0,memdev=m0", "-numa", "node,nodeid=1,cpus=1,memdev=m1",
        "-numa", "node,nodeid=2,cpus=2,memdev=m2", "-numa", "node,nodeid=3,cpus=3,memdev=m3",
        "-numa", "dist,src=0,dst=1,val=40", "-numa", "dist,src=0,dst=2,val=15", "-numa", "dist,src=0,dst=3,val=30",
        "-numa", "dist,src=1,dst=2,val=30", "-numa", "dist,src=1,dst=3,val=15", "-numa", "dist,src=2,dst=3,val=40",
    ];

    public static TheoryData<string, string[], string[]> Machines => new()
    {
        { "x64", TwoNodes, ["0 1", "1 0"] },
        { "x64", FourNodes, ["0 2 3 1", "1 3 2 0", "2 0 1 3", "3 1 0 2"] },
        { "arm64", TwoNodes, ["0 1", "1 0"] },
        { "arm64", FourNodes, ["0 2 3 1", "1 3 2 0", "2 0 1 3", "3 1 0 2"] },
    };

    [Theory]
    [MemberData(nameof(Machines))]
    public async Task MemoryAndThreadsAreAtHomeAndAFullNodeLeadsToTheNearest(string arch, string[] qemuArguments, string[] orders)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: qemuArguments, scenario: "numa");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);

        Assert.False(result.TimedOut, $"{arch} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        var lines = SerialOutput.Lines(result.StandardOutput);
        foreach (var order in orders)
        {
            Assert.True(SerialOutput.HasLine(lines, $"numa: from node {order[0]} memory comes from {order}"), $"{arch}: not in the order {order}.\n{result.Transcript}");
            Assert.True(SerialOutput.HasLine(lines, $"node {order[0]}: [0-9]+ MiB free of [0-9]+ MiB"), $"{arch}: no report of node {order[0]}.\n{result.Transcript}");
        }

        Assert.True(SerialOutput.HasLine(lines, "numa: every node has given and got back all it had"), $"{arch}: not to its end.\n{result.Transcript}");
    }
}
