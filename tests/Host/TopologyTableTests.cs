using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// CPU topology from platform tables (#25): the ACPI PPTT walk (threads, cores, clusters, packages, caches),
/// SRAT affinity, and the device tree's cpu-map, numa-node-id and capacity-dmips-mhz. The PPTT is shaped like
/// QEMU's arm virt one (root and socket both flagged as packages, core, thread leaves), plus cache nodes QEMU
/// does not build.
/// </summary>
public sealed unsafe class TopologyTableTests
{
    private const uint Package = 1u << 0;
    private const uint IdValid = 1u << 1;
    private const uint Thread = 1u << 2;
    private const uint Leaf = 1u << 3;
    private const uint Identical = 1u << 4;

    [Fact]
    public void APpttThreadLeafGivesItsCoreAndTheNearestPackage()
    {
        // root 36, socket 56, core 76 (threads 96, 116), core 136 (threads 156, 176)
        var body = new List<byte>();
        body.AddRange(Processor(Package | Identical, parent: 0, uid: 0));
        body.AddRange(Processor(Package | Identical, parent: 36, uid: 0));
        body.AddRange(Processor(Identical, parent: 56, uid: 0));
        body.AddRange(Processor(IdValid | Thread | Leaf, parent: 76, uid: 0));
        body.AddRange(Processor(IdValid | Thread | Leaf, parent: 76, uid: 1));
        body.AddRange(Processor(Identical, parent: 56, uid: 1));
        body.AddRange(Processor(IdValid | Thread | Leaf, parent: 136, uid: 2));
        body.AddRange(Processor(IdValid | Thread | Leaf, parent: 136, uid: 3));

        var place = Describe(body, uid: 3);

        Assert.Equal("PPTT", place.Source);
        Assert.Equal((176u, 136u, 56u, 56u), (place.Thread, place.Core, place.Cluster, place.Package));
        Assert.Equal(0, place.CacheCount);
    }

    [Fact]
    public void ACoreLeafWithAClusterAboveItGivesTheCluster()
    {
        // package 36, cluster 56, core leaves 76 (uid 0) and 96 (uid 1)
        var body = new List<byte>();
        body.AddRange(Processor(Package, parent: 0, uid: 0));
        body.AddRange(Processor(0, parent: 36, uid: 0));
        body.AddRange(Processor(IdValid | Leaf, parent: 56, uid: 0));
        body.AddRange(Processor(IdValid | Leaf, parent: 56, uid: 1));

        var place = Describe(body, uid: 1);

        Assert.Equal((0u, 96u, 56u, 36u), (place.Thread, place.Core, place.Cluster, place.Package));
    }

    [Fact]
    public void CachesFollowTheLeafsResourcesThenTheNextLevelChain()
    {
        // package 36 (resource: L3 at 116), core leaf 60 (resources: L1d 140, L1i 164); L1d -> L2 188
        var body = new List<byte>();
        body.AddRange(Processor(Package, parent: 0, uid: 0, resources: [116]));
        body.AddRange(Processor(IdValid | Leaf, parent: 36, uid: 9, resources: [140, 164]));
        body.AddRange(new byte[116 - 36 - body.Count]);
        body.AddRange(Cache(kib: 16384, line: 64, kind: 2, next: 0));
        body.AddRange(Cache(kib: 64, line: 64, kind: 0, next: 188));
        body.AddRange(Cache(kib: 64, line: 64, kind: 1, next: 188));
        body.AddRange(Cache(kib: 1024, line: 64, kind: 2, next: 0));

        var place = Describe(body, uid: 9);

        Assert.Equal(4, place.CacheCount);
        Assert.Equal(64u, place.CacheKiB[0]);
        Assert.Equal((byte)1, place.CacheType[0]);
        Assert.Equal(1024u, place.CacheKiB[1]);
        Assert.Equal((byte)2, place.CacheType[2]);
        Assert.Equal(16384u, place.CacheKiB[3]);
        Assert.Equal(116u, place.LastLevelCache);
    }

    [Fact]
    public void AnUnknownUidIsNotDescribed()
    {
        var body = new List<byte>();
        body.AddRange(Processor(Package, parent: 0, uid: 0));
        body.AddRange(Processor(IdValid | Leaf, parent: 36, uid: 4));

        using var table = Load(AcpiImage.Table("PPTT", [.. body], revision: 2));
        Assert.True(Pptt.TryRead(table.Pointer, (uint)table.Size, out var pptt));
        var place = new CpuPlace();
        Assert.False(pptt.TryDescribe(5, ref place));
    }

    [Fact]
    public void SratGivesNodesByApicIdAndByUidIgnoringDisabledEntries()
    {
        var body = new List<byte>(new byte[12]);
        body.AddRange([0, 16, 3, 9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);                       // APIC 9, disabled
        body.AddRange([0, 16, 4, 9, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);                       // APIC 9 -> node 4
        body.AddRange([2, 24, 0, 0, .. U32(6), .. U32(300), .. U32(1), .. U32(0), .. U32(0)]);  // x2APIC 300 -> 6
        body.AddRange([3, 18, .. U32(2), .. U32(7), .. U32(1), .. U32(0)]);                     // GICC UID 7 -> 2
        body.AddRange([7, 20, 0, 0, .. U32(3), .. U32(11), .. U32(1), .. U32(0)]);              // RINTC UID 11 -> 3

        using var table = Load(AcpiImage.Table("SRAT", [.. body], revision: 3));
        Assert.True(Srat.TryRead(table.Pointer, (uint)table.Size, out var srat));

        Assert.True(srat.TryFindApicNode(9, out var apic9));
        Assert.Equal(4u, apic9);
        Assert.True(srat.TryFindApicNode(300, out var apic300));
        Assert.Equal(6u, apic300);
        Assert.True(srat.TryFindUidNode(7, out var gicc));
        Assert.Equal(2u, gicc);
        Assert.True(srat.TryFindUidNode(11, out var rintc));
        Assert.Equal(3u, rintc);
        Assert.False(srat.TryFindApicNode(10, out _));
    }

    [Fact]
    public void ACpuMapGivesSocketClusterCoreAndThread()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("")
                .BeginNode("cpus")
                    .BeginNode("cpu@0").Cell("reg", 0).Cell("phandle", 1).EndNode()
                    .BeginNode("cpu@1").Cell("reg", 1).Cell("phandle", 2).Cell("numa-node-id", 1).EndNode()
                    .BeginNode("cpu-map")
                        .BeginNode("socket0").BeginNode("cluster0")
                            .BeginNode("core0")
                                .BeginNode("thread0").Cell("cpu", 1).EndNode()
                                .BeginNode("thread1").Cell("cpu", 2).EndNode()
                            .EndNode()
                        .EndNode().EndNode()
                    .EndNode()
                .EndNode()
            .EndNode()
            .Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        var first = DescribeCpu(tree, 0);
        var second = DescribeCpu(tree, 1);

        Assert.Equal("cpu-map", second.Source);
        Assert.Equal((first.Package, first.Cluster, first.Core), (second.Package, second.Cluster, second.Core));
        Assert.Equal((0u, 1u), (first.Thread, second.Thread));
        Assert.Equal((0u, 1u), (first.Node, second.Node));
        Assert.NotEqual(first.Package, first.Cluster);
    }

    [Fact]
    public void BigLittleCoresCarryTheirCapacityAsAScale()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("")
                .BeginNode("cpus")
                    .BeginNode("cpu@0").Cell("reg", 0).Cell("phandle", 1).Cell("capacity-dmips-mhz", 1024).EndNode()
                    .BeginNode("cpu@100").Cell("reg", 0x100).Cell("phandle", 2).Cell("capacity-dmips-mhz", 578).EndNode()
                    .BeginNode("cpu-map")
                        .BeginNode("cluster0").BeginNode("core0").Cell("cpu", 1).EndNode().EndNode()
                        .BeginNode("cluster1").BeginNode("core0").Cell("cpu", 2).EndNode().EndNode()
                    .EndNode()
                .EndNode()
            .EndNode()
            .Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        var big = DescribeCpu(tree, 0);
        var little = DescribeCpu(tree, 0x100);

        Assert.Equal((1024u, 578u), (big.RelativePerformance, little.RelativePerformance));
        Assert.True(little.RelativePerformanceIsScale);
        Assert.Equal(big.Package, little.Package);
        Assert.NotEqual(big.Cluster, little.Cluster);
    }

    [Fact]
    public void CapacityIsIgnoredUnlessEveryCpuHasIt()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("")
                .BeginNode("cpus")
                    .BeginNode("cpu@0").Cell("reg", 0).Cell("phandle", 1).Cell("capacity-dmips-mhz", 1024).EndNode()
                    .BeginNode("cpu@1").Cell("reg", 1).Cell("phandle", 2).EndNode()
                .EndNode()
            .EndNode()
            .Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindCpuNode(0, out var cpu));
        var place = new CpuPlace();

        Assert.False(CpuMap.TryDescribe(tree, cpu, ref place));
        Assert.Equal(0u, place.RelativePerformance);
    }

    private static CpuPlace DescribeCpu(FlattenedDeviceTree tree, ulong reg)
    {
        Assert.True(tree.TryFindCpuNode(reg, out var cpu));
        var place = new CpuPlace();
        Assert.True(CpuMap.TryDescribe(tree, cpu, ref place));
        return place;
    }

    private static CpuPlace Describe(List<byte> body, uint uid)
    {
        using var table = Load(AcpiImage.Table("PPTT", [.. body], revision: 2));
        Assert.True(Pptt.TryRead(table.Pointer, (uint)table.Size, out var pptt));
        var place = new CpuPlace();
        Assert.True(pptt.TryDescribe(uid, ref place));
        return place;
    }

    private static byte[] Processor(uint flags, uint parent, uint uid, uint[]? resources = null)
    {
        resources ??= [];
        var node = new List<byte> { 0, (byte)(20 + 4 * resources.Length), 0, 0 };
        node.AddRange(U32(flags));
        node.AddRange(U32(parent));
        node.AddRange(U32(uid));
        node.AddRange(U32((uint)resources.Length));
        foreach (var resource in resources)
            node.AddRange(U32(resource));
        return [.. node];
    }

    // A type 1 cache node: size, type and line size valid; attributes bits 3:2 = kind (0 data, 1 instruction, 2 unified).
    private static byte[] Cache(uint kib, ushort line, int kind, uint next)
    {
        var node = new List<byte> { 1, 24, 0, 0 };
        node.AddRange(U32((1u << 0) | (1u << 4) | (1u << 6)));
        node.AddRange(U32(next));
        node.AddRange(U32(kib * 1024));
        node.AddRange(U32(0));
        node.Add(0);
        node.Add((byte)(kind << 2));
        node.AddRange(BitConverter.GetBytes(line));
        return [.. node];
    }

    private static byte[] U32(uint value) => BitConverter.GetBytes(value);

    private static NativeBuffer Load(byte[] bytes)
    {
        var buffer = new NativeBuffer(bytes.Length);
        buffer.Write(bytes);
        return buffer;
    }
}
