using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    /// <summary>AMD's topology leaves (#25; APM Vol. 3 App. E).</summary>
    internal struct AmdTopology : ICpuVendor
    {
        private const uint LeafExtendedFeatures = 0x8000_0001;
        private const uint LeafAddressSizes = 0x8000_0008;
        private const uint LeafCaches = 0x8000_001D;
        private const uint LeafProcessorTopology = 0x8000_001E;
        private const uint LeafExtendedTopology = 0x8000_0026;
        private const uint TopologyExtensions = 1u << 22;
        private const uint Heterogeneous = 1u << 30;
        private const uint EfficiencyRanking = 1u << 29;
        private const uint LevelCore = 1;
        private const uint MaxCacheLeaves = 8;
        private const uint MaxLevels = 6;

        // 8000_0008 ECX: ApicIdSize bounds the package (or NC + 1 when it is 0); with TopologyExtensions,
        // 8000_001E's threads per compute unit split it.
        public void LegacyShifts(in CpuidSnapshot cpuid, out int threadShift, out int packageShift)
        {
            var sizes = cpuid.Get(LeafAddressSizes).Ecx;
            var apicIdSize = (int)((sizes >> 12) & 0xF);
            packageShift = apicIdSize != 0 ? apicIdSize : X64Topology.BitsFor((sizes & 0xFF) + 1);
            threadShift = HasTopologyExtensions(cpuid)
                ? X64Topology.BitsFor(((cpuid.Get(LeafProcessorTopology).Ebx >> 8) & 0xFF) + 1)
                : 0;
        }

        // 8000_001D is reserved unless TopologyExtensions is set (QEMU's TCG answers it anyway).
        public int AddCaches(in CpuidSnapshot cpuid, ref CpuPlace place)
        {
            if (!HasTopologyExtensions(cpuid))
                return -1;

            var lastShift = -1;
            var lastLevel = 0;
            for (uint sub = 0; sub < MaxCacheLeaves; sub++)
            {
                if (!cpuid.TryGet(LeafCaches, sub, out var leaf) || (leaf.Eax & 0x1F) == 0)
                    break;
                var sharers = X64Topology.AddCacheLeaf(leaf, ref place);
                var level = (int)((leaf.Eax >> 5) & 0x7);
                if (level >= lastLevel)
                {
                    lastLevel = level;
                    lastShift = X64Topology.BitsFor(sharers);
                }
            }

            return lastShift;
        }

        // 8000_0026's core level: CoreType values are product-specific (APM: "refer to the Processor
        // Programming Reference"), so the class comes from PwrEfficiencyRanking, lower being less power and
        // less performance, compared across CPUs once all are described.
        public void DescribeHybrid(in CpuidSnapshot cpuid, ref CpuPlace place)
        {
            for (uint level = 0; level < MaxLevels; level++)
            {
                if (!cpuid.TryGet(LeafExtendedTopology, level, out var leaf) || ((leaf.Ecx >> 8) & 0xFF) == 0)
                    return;
                if (((leaf.Ecx >> 8) & 0xFF) != LevelCore)
                    continue;
                if ((leaf.Eax & Heterogeneous) != 0 && (leaf.Eax & EfficiencyRanking) != 0)
                {
                    place.RelativePerformance = ((leaf.Ebx >> 16) & 0xFF) + 1;
                    place.RelativePerformanceIsScale = false;
                }

                return;
            }
        }

        private static bool HasTopologyExtensions(in CpuidSnapshot cpuid) =>
            (cpuid.Get(LeafExtendedFeatures).Ecx & TopologyExtensions) != 0;
    }
}
