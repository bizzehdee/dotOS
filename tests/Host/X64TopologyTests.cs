using DotKernel.Hal.Contracts;
using DotKernel.Hal.X64;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// x64 topology from CPUID (src/Kernel/Hal/X64/Topology, #25): leaf 0x0B and 0x1F domains, the vendors'
/// legacy leaves, Intel leaf 4 and AMD 8000_001D caches, and the hybrid leaves, from recorded register
/// values. The QEMU values are those `cpu_x86_cpuid` gives for -smp 8,sockets=1,cores=4,threads=2.
/// </summary>
public sealed unsafe class X64TopologyTests
{
    [Fact]
    public void QemusAmdMaxWithoutTopologyExtensionsGivesCoresAndThreadsFromLeaf0B()
    {
        var cpuid = QemuLeaf0B(apicId: 5);
        cpuid.Add(0x8000_0001, 0, Regs(ecx: 0));

        X64Topology.Describe<AmdTopology>(cpuid, out var place);

        Assert.Equal("CPUID leaf 0xB", place.Source);
        Assert.Equal((1u, 2u, 0u), (place.Thread, place.Core, place.Package));
        Assert.Equal(0, place.CacheCount);
        Assert.Equal(place.Package, place.LastLevelCache);
        Assert.Equal(CpuPlace.FullCapacity, place.Capacity);
    }

    [Fact]
    public void IntelLeaf4GivesCachesAndTheLastLevelSharingSet()
    {
        var cpuid = QemuLeaf0B(apicId: 6);
        cpuid.Add(4, 0, Cache(type: 1, level: 1, sharers: 2, kib: 32, ways: 8));
        cpuid.Add(4, 1, Cache(type: 2, level: 1, sharers: 2, kib: 32, ways: 8));
        cpuid.Add(4, 2, Cache(type: 3, level: 2, sharers: 2, kib: 4096, ways: 16));
        cpuid.Add(4, 3, Cache(type: 3, level: 3, sharers: 8, kib: 16384, ways: 16));
        cpuid.Add(4, 4, Regs());

        X64Topology.Describe<IntelTopology>(cpuid, out var place);

        Assert.Equal(4, place.CacheCount);
        Assert.Equal((byte)3, place.CacheLevel[3]);
        Assert.Equal(16384u, place.CacheKiB[3]);
        Assert.Equal((ushort)8, place.CacheSharedBy[3]);
        Assert.Equal((ushort)64, place.CacheLineBytes[0]);
        Assert.Equal(6u >> 3, place.LastLevelCache);
    }

    [Fact]
    public void Leaf1FModulesBecomeClustersAndThePackageIsTheLastDomain()
    {
        var cpuid = new CpuidSnapshot();
        const uint apic = 0b10_1_10_1;     // package 1, module 1, core 2, thread 1
        cpuid.Add(1, 0, Regs(ebx: (apic & 0xFF) << 24));
        cpuid.Add(0x1F, 0, Regs(eax: 1, ebx: 2, ecx: 0x100, edx: apic));
        cpuid.Add(0x1F, 1, Regs(eax: 3, ebx: 8, ecx: 0x201, edx: apic));
        cpuid.Add(0x1F, 2, Regs(eax: 5, ebx: 32, ecx: 0x302, edx: apic));
        cpuid.Add(0x1F, 3, Regs(eax: 0, ebx: 0, ecx: 0x003, edx: apic));

        X64Topology.Describe<IntelTopology>(cpuid, out var place);

        Assert.Equal("CPUID leaf 0x1F", place.Source);
        Assert.Equal(1u, place.Thread);
        Assert.Equal(apic >> 1, place.Core);
        Assert.Equal(apic >> 3, place.Cluster);
        Assert.Equal(apic >> 5, place.Package);
    }

    [Fact]
    public void WithoutLeaf0BIntelSplitsLeaf1sCountByLeaf4sCores()
    {
        var cpuid = new CpuidSnapshot();
        cpuid.Add(1, 0, Regs(ebx: (5u << 24) | (8u << 16), edx: 1u << 28));
        cpuid.Add(4, 0, Regs(eax: 1 | (1 << 5) | (3u << 26)));

        X64Topology.Describe<IntelTopology>(cpuid, out var place);

        Assert.Equal("CPUID leaf 0x1", place.Source);
        Assert.Equal((1u, 2u, 0u), (place.Thread, place.Core, place.Package));
    }

    [Fact]
    public void WithoutLeaf0BAmdUsesApicIdSizeAndThreadsPerComputeUnit()
    {
        var cpuid = new CpuidSnapshot();
        cpuid.Add(1, 0, Regs(ebx: 13u << 24));
        cpuid.Add(0x8000_0001, 0, Regs(ecx: 1u << 22));
        cpuid.Add(0x8000_0008, 0, Regs(ecx: 3u << 12));
        cpuid.Add(0x8000_001E, 0, Regs(ebx: 1u << 8));

        X64Topology.Describe<AmdTopology>(cpuid, out var place);

        Assert.Equal((1u, 6u, 1u), (place.Thread, place.Core, place.Package));
    }

    [Fact]
    public void AmdReadsCachesOnlyWithTopologyExtensions()
    {
        var without = QemuLeaf0B(apicId: 2);
        without.Add(0x8000_001D, 0, Cache(type: 3, level: 3, sharers: 8, kib: 16384, ways: 16));
        var with = QemuLeaf0B(apicId: 2);
        with.Add(0x8000_0001, 0, Regs(ecx: 1u << 22));
        with.Add(0x8000_001D, 0, Cache(type: 3, level: 3, sharers: 8, kib: 16384, ways: 16));

        X64Topology.Describe<AmdTopology>(without, out var plain);
        X64Topology.Describe<AmdTopology>(with, out var extended);

        Assert.Equal(0, plain.CacheCount);
        Assert.Equal(1, extended.CacheCount);
        Assert.Equal(16384u, extended.CacheKiB[0]);
    }

    [Theory]
    [InlineData(0x40u, "Performance")]
    [InlineData(0x20u, "Efficiency")]
    [InlineData(0x10u, "Unknown")]
    public void IntelHybridPartsGetTheirClassFromLeaf1A(uint coreType, string expectedClass)
    {
        var expected = Enum.Parse<CoreClass>(expectedClass);
        var cpuid = QemuLeaf0B(apicId: 0);
        cpuid.Add(7, 0, Regs(edx: 1u << 15));
        cpuid.Add(0x1A, 0, Regs(eax: coreType << 24));

        X64Topology.Describe<IntelTopology>(cpuid, out var place);

        Assert.Equal(expected, place.Class);
        Assert.Equal(CpuPlace.FullCapacity, place.Capacity);
    }

    [Fact]
    public void Leaf1AIsIgnoredWithoutTheHybridFlag()
    {
        var cpuid = QemuLeaf0B(apicId: 0);
        cpuid.Add(7, 0, Regs());
        cpuid.Add(0x1A, 0, Regs(eax: 0x20u << 24));

        X64Topology.Describe<IntelTopology>(cpuid, out var place);

        Assert.Equal(CoreClass.Unknown, place.Class);
    }

    [Fact]
    public void AmdHeterogeneousCoresReportTheirEfficiencyRankingAsAnOrder()
    {
        var cpuid = QemuLeaf0B(apicId: 0);
        cpuid.Add(0x8000_0026, 0, Regs(eax: (1u << 30) | (1u << 29) | 1, ebx: (5u << 16) | 2, ecx: 0x100));
        cpuid.Add(0x8000_0026, 1, Regs(eax: 4, ebx: 16, ecx: 0x201));
        cpuid.Add(0x8000_0026, 2, Regs(ecx: 0x002));

        X64Topology.Describe<AmdTopology>(cpuid, out var place);

        Assert.Equal(6u, place.RelativePerformance);
        Assert.False(place.RelativePerformanceIsScale);
    }

    [Fact]
    public void TheApicIdComesFromTheExtendedLeafWhenThereIsOne()
    {
        var cpuid = QemuLeaf0B(apicId: 300);
        Assert.Equal(300u, X64Topology.ApicId(cpuid));
        var legacy = new CpuidSnapshot();
        legacy.Add(1, 0, Regs(ebx: 7u << 24));
        Assert.Equal(7u, X64Topology.ApicId(legacy));
    }

    // Leaf 0x0B for a package of 4 cores × 2 threads: SMT width 1, core width 2.
    private static CpuidSnapshot QemuLeaf0B(uint apicId)
    {
        var cpuid = new CpuidSnapshot();
        cpuid.Add(1, 0, Regs(ebx: ((apicId & 0xFF) << 24) | (8u << 16), edx: 1u << 28));
        cpuid.Add(0x0B, 0, Regs(eax: 1, ebx: 2, ecx: 0x100, edx: apicId));
        cpuid.Add(0x0B, 1, Regs(eax: 3, ebx: 8, ecx: 0x201, edx: apicId));
        cpuid.Add(0x0B, 2, Regs(eax: 0, ebx: 0, ecx: 0x002, edx: apicId));
        return cpuid;
    }

    // A leaf 4 / 8000_001D cache with 64-byte lines and one partition.
    private static CpuidResult Cache(uint type, uint level, uint sharers, uint kib, uint ways)
    {
        var sets = kib * 1024 / (64 * ways);
        return Regs(eax: type | (level << 5) | ((sharers - 1) << 14), ebx: 63 | ((ways - 1) << 22), ecx: sets - 1);
    }

    private static CpuidResult Regs(uint eax = 0, uint ebx = 0, uint ecx = 0, uint edx = 0) =>
        new() { Eax = eax, Ebx = ebx, Ecx = ecx, Edx = edx };
}
