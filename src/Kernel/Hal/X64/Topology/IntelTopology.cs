using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    /// <summary>Intel's topology leaves (#25; SDM Vol. 1 ch. 21, Vol. 3A §11.9).</summary>
    internal struct IntelTopology : ICpuVendor
    {
        private const uint LeafFeatures = 0x01;
        private const uint LeafCaches = 0x04;
        private const uint LeafStructuredFeatures = 0x07;
        private const uint LeafHybrid = 0x1A;
        private const uint HtFlag = 1u << 28;
        private const uint HybridFlag = 1u << 15;
        private const uint CoreTypeAtom = 0x20;
        private const uint CoreTypeCore = 0x40;
        private const uint MaxCacheLeaves = 8;

        // Leaf 1's logical-processor count (with HTT) bounds the package; leaf 4's core count splits it.
        public void LegacyShifts(in CpuidSnapshot cpuid, out int threadShift, out int packageShift)
        {
            var features = cpuid.Get(LeafFeatures);
            var logical = (features.Edx & HtFlag) != 0 ? (features.Ebx >> 16) & 0xFF : 1;
            packageShift = X64Topology.BitsFor(logical);
            var cores = cpuid.TryGet(LeafCaches, 0, out var caches) && (caches.Eax & 0x1F) != 0 ? ((caches.Eax >> 26) & 0x3F) + 1 : 1;
            threadShift = packageShift - X64Topology.BitsFor(cores);
            if (threadShift < 0)
                threadShift = 0;
        }

        public int AddCaches(in CpuidSnapshot cpuid, ref CpuPlace place)
        {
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

        // Leaf 0x1A's core type says which microarchitecture a hybrid part's core has; the SDM warns its value
        // ranks nothing, so it gives the class and leaves capacity to a later source (HFI).
        public void DescribeHybrid(in CpuidSnapshot cpuid, ref CpuPlace place)
        {
            if ((cpuid.Get(LeafStructuredFeatures).Edx & HybridFlag) == 0 || !cpuid.TryGet(LeafHybrid, 0, out var hybrid))
                return;
            var type = hybrid.Eax >> 24;
            place.Class = type == CoreTypeCore ? CoreClass.Performance : type == CoreTypeAtom ? CoreClass.Efficiency : CoreClass.Unknown;
        }
    }
}
