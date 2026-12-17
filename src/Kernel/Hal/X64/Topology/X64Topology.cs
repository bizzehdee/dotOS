using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    /// <summary>
    /// Decodes one CPU's place from its CPUID leaves (#25; Intel SDM Vol. 3A §11.9, AMD APM Vol. 3 App. E).
    /// IDs come from the x2APIC ID: leaf 0x1F, else 0x0B, gives the shift to each domain (both vendors
    /// document 0x0B); else the vendor's legacy leaves. The core ID keeps the package bits, so every ID is
    /// unique machine-wide.
    /// </summary>
    internal static class X64Topology
    {
        private const uint LeafFeatures = 0x01;
        private const uint LeafExtendedTopology = 0x0B;
        private const uint LeafExtendedTopologyV2 = 0x1F;
        private const int MaxLevels = 8;
        private const uint DomainThread = 1;
        private const uint DomainCore = 2;

        public static void Describe<TVendor>(in CpuidSnapshot cpuid, out CpuPlace place)
            where TVendor : struct, ICpuVendor
        {
            var vendor = default(TVendor);
            place = default;
            place.Capacity = CpuPlace.FullCapacity;

            var apicId = cpuid.Get(LeafFeatures).Ebx >> 24;
            int threadShift, coreShift, packageShift;
            if (TryExtendedTopology(cpuid, LeafExtendedTopologyV2, out threadShift, out coreShift, out packageShift, out var x2ApicId))
            {
                apicId = x2ApicId;
                place.Source = "CPUID leaf 0x1F";
            }
            else if (TryExtendedTopology(cpuid, LeafExtendedTopology, out threadShift, out coreShift, out packageShift, out x2ApicId))
            {
                apicId = x2ApicId;
                place.Source = "CPUID leaf 0xB";
            }
            else
            {
                vendor.LegacyShifts(cpuid, out threadShift, out packageShift);
                coreShift = packageShift;
                place.Source = "CPUID leaf 0x1";
            }

            place.Thread = apicId & ((1u << threadShift) - 1);
            place.Core = apicId >> threadShift;
            place.Cluster = apicId >> coreShift;
            place.Package = apicId >> packageShift;

            var lastLevelShift = vendor.AddCaches(cpuid, ref place);
            place.LastLevelCache = lastLevelShift >= 0 ? apicId >> lastLevelShift : place.Package;
            vendor.DescribeHybrid(cpuid, ref place);
        }

        /// <summary>The CPU's x2APIC ID from leaf 0x1F or 0x0B, else its 8-bit initial APIC ID from leaf 1.</summary>
        public static uint ApicId(in CpuidSnapshot cpuid)
        {
            if (cpuid.TryGet(LeafExtendedTopologyV2, 0, out var v2) && (v2.Ebx & 0xFFFF) != 0)
                return v2.Edx;
            if (cpuid.TryGet(LeafExtendedTopology, 0, out var v1) && (v1.Ebx & 0xFFFF) != 0)
                return v1.Edx;
            return cpuid.Get(LeafFeatures).Ebx >> 24;
        }

        /// <summary>ceil(log2(count)): the bits needed to number <paramref name="count"/> things.</summary>
        public static int BitsFor(uint count)
        {
            var bits = 0;
            while ((1u << bits) < count && bits < 31)
                bits++;
            return bits;
        }

        /// <summary>A leaf 0x04 or 0x8000001D cache sub-leaf, added to <paramref name="place"/>; its sharers.</summary>
        public static uint AddCacheLeaf(CpuidResult leaf, ref CpuPlace place)
        {
            var type = (byte)(leaf.Eax & 0x1F);
            var level = (byte)((leaf.Eax >> 5) & 0x7);
            var sharers = ((leaf.Eax >> 14) & 0xFFF) + 1;
            ulong line = (leaf.Ebx & 0xFFF) + 1;
            ulong partitions = ((leaf.Ebx >> 12) & 0x3FF) + 1;
            ulong ways = ((leaf.Ebx >> 22) & 0x3FF) + 1;
            ulong sets = (ulong)leaf.Ecx + 1;
            place.AddCache(level, type, (uint)(ways * partitions * line * sets / 1024), (ushort)line, (ushort)sharers);
            return sharers;
        }

        // Sub-leaves until EBX[15:0] = 0 or the domain type is 0. The thread domain's shift reaches the core,
        // the core domain's reaches whatever is above (module, die or package), and the last one's the package.
        private static bool TryExtendedTopology(in CpuidSnapshot cpuid, uint leaf, out int threadShift, out int coreShift, out int packageShift, out uint x2ApicId)
        {
            threadShift = coreShift = packageShift = -1;
            x2ApicId = 0;
            for (uint sub = 0; sub < MaxLevels; sub++)
            {
                if (!cpuid.TryGet(leaf, sub, out var level) || (level.Ebx & 0xFFFF) == 0)
                    break;
                var domain = (level.Ecx >> 8) & 0xFF;
                if (domain == 0)
                    break;
                var shift = (int)(level.Eax & 0x1F);
                x2ApicId = level.Edx;
                if (domain == DomainThread)
                    threadShift = shift;
                else if (domain == DomainCore)
                    coreShift = shift;
                packageShift = shift;
            }

            if (packageShift < 0)
                return false;
            if (threadShift < 0)
                threadShift = 0;
            if (coreShift < 0)
                coreShift = packageShift;
            return true;
        }
    }
}
