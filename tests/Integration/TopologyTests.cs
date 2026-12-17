using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// CPU topology (scenario topology, #25) with QEMU's -smp 8,sockets=1,cores=4,threads=2: x64 from CPUID leaf
/// 0x0B (AMD-flavoured -cpu max, and with the Intel vendor, whose leaf 4 adds caches), arm64 from the PPTT and
/// from the device tree's cpu-map, each with and without two NUMA nodes (SRAT, numa-node-id); riscv64 from the
/// device tree, where QEMU ignores -smp threads and makes each NUMA node a cluster.
/// </summary>
public sealed partial class TopologyTests
{
    private static readonly string[] EightCpus = ["-smp", "8,sockets=1,cores=4,threads=2"];
    private static readonly string[] TwoNodes =
    [
        "-object", "memory-backend-ram,id=m0,size=512M", "-object", "memory-backend-ram,id=m1,size=512M",
        "-numa", "node,nodeid=0,cpus=0-3,memdev=m0", "-numa", "node,nodeid=1,cpus=4-7,memdev=m1",
    ];

    public static TheoryData<string, string[], string, int> CoresAndThreads => new()
    {
        { "x64", EightCpus, "CPUID leaf 0xB", 1 },
        { "x64", [.. EightCpus, "-cpu", "max,vendor=GenuineIntel"], "CPUID leaf 0xB", 1 },
        { "x64", [.. EightCpus, .. TwoNodes], "CPUID leaf 0xB", 2 },
        { "arm64", EightCpus, "PPTT", 1 },
        { "arm64", [.. EightCpus, .. TwoNodes], "PPTT", 2 },
        { "arm64", [.. EightCpus, "-machine", "virt,acpi=off"], "cpu-map", 1 },
        { "arm64", [.. EightCpus, "-machine", "virt,acpi=off", .. TwoNodes], "cpu-map", 2 },
    };

    [Theory]
    [MemberData(nameof(CoresAndThreads))]
    public async Task FourCoresOfTwoThreadsAreFoundOnEachNode(string arch, string[] qemuArguments, string source, int nodes)
    {
        var (lines, result, machine) = await BootAsync(arch, qemuArguments);
        var nodeText = nodes == 1 ? "1 node" : $"{nodes} nodes";

        Assert.True(SerialOutput.HasLine(lines, $"topology: 1 package, 4 cores, 8 threads, {nodeText}, 1 last-level cache, from {source}"),
            $"{machine}: wrong topology summary.\n{result.Transcript}");
        for (var cpu = 0; cpu < 8; cpu++)
        {
            var node = nodes == 1 ? 0 : cpu / 4;
            Assert.True(SerialOutput.HasLine(lines, $"cpu {cpu}: package 0, cluster 0, core {cpu / 2}, thread {cpu % 2}, node {node}, LLC 0, capacity 1024"),
                $"{machine}: CPU {cpu} is in the wrong place.\n{result.Transcript}");
        }
    }

    [Fact]
    public async Task IntelLeaf4GivesTheCachesAndWhoSharesThem()
    {
        var (lines, result, machine) = await BootAsync("x64", [.. EightCpus, "-cpu", "max,vendor=GenuineIntel"]);

        Assert.True(SerialOutput.HasLine(lines, "caches: L1d [0-9]+ KiB shared by 2, L1i [0-9]+ KiB shared by 2, L2 [0-9]+ [KM]iB shared by 2, L3 [0-9]+ MiB shared by 8"),
            $"{machine}: wrong cache report.\n{result.Transcript}");
    }

    [Fact]
    public async Task Riscv64NumaNodesBecomeClustersOfOneCoreEach()
    {
        var (lines, result, machine) = await BootAsync("riscv64", ["-smp", "8", .. TwoNodes]);

        Assert.True(SerialOutput.HasLine(lines, "topology: 1 package, 8 cores, 8 threads, 2 nodes, 1 last-level cache, from cpu-map"),
            $"{machine}: wrong topology summary.\n{result.Transcript}");
        var places = lines.Select(line => CpuLine().Match(line)).Where(match => match.Success).ToList();
        Assert.Equal(8, places.Count);
        foreach (var node in new[] { "0", "1" })
        {
            var onNode = places.Where(match => match.Groups["node"].Value == node).ToList();
            Assert.True(onNode.Count == 4, $"{machine}: node {node} has {onNode.Count} CPUs.\n{result.Transcript}");
            Assert.Single(onNode.Select(match => match.Groups["cluster"].Value).Distinct());
        }
    }

    private static async Task<(IReadOnlyList<string> Lines, ProcessResult Result, string Machine)> BootAsync(string arch, string[] qemuArguments)
    {
        _ = RepositoryLayout.KernelImage(arch);
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: qemuArguments, scenario: "topology");
        var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
        var machine = $"{arch} with {string.Join(' ', qemuArguments)}";
        Assert.False(result.TimedOut, $"{machine} did not finish within {Qemu.BootTimeout}.\n{result.Transcript}");
        Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{machine}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        return (SerialOutput.Lines(result.StandardOutput), result, machine);
    }

    [GeneratedRegex(@"^cpu [0-9]+: package 0, cluster (?<cluster>[0-9]+), core [0-9]+, thread 0, node (?<node>[0-9]+), LLC [0-9]+, capacity 1024$")]
    private static partial Regex CpuLine();
}
