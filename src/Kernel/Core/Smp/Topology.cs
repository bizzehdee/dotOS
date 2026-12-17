using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Smp
{
    /// <summary>
    /// Where every CPU sits (#25): each CPU describes itself as it starts (<c>IHalCpu.DescribeThisCpu</c>); once
    /// all are online the IDs are renumbered densely from 0 in CPU order, and relative performance becomes
    /// capacity and class. For the scheduler's placement (#26) and the boot report.
    /// </summary>
    internal static unsafe class Topology
    {
        private const int CacheTypeData = 1;
        private const int CacheTypeInstruction = 2;
        private const uint NoValue = 0xFFFF_FFFF;

        private static CpuPlace[] s_places;
        private static Dense[] s_dense;

        public static int PackageCount { get; private set; }

        public static int CoreCount { get; private set; }

        public static int NodeCount { get; private set; }

        public static int LastLevelCacheCount { get; private set; }

        public static int PerformanceCores { get; private set; }

        public static int EfficiencyCores { get; private set; }

        [KernelAllocates]
        public static void Initialise()
        {
            s_places = new CpuPlace[Cpus.Count];
            s_dense = new Dense[Cpus.Count];
        }

        /// <summary>On each CPU, interrupts masked, after its interrupt set-up.</summary>
        public static void DescribeThisCpu()
        {
            if (s_places == null)
                return;
            HalCpu.DescribeThisCpu(InterruptStartup.Platform, out s_places[Cpus.CurrentIndex]);
        }

        /// <summary>Package, core, thread (within its core), node and last-level cache of CPU <paramref name="cpu"/>, dense from 0.</summary>
        public static int Package(int cpu) => s_dense[cpu].Package;

        public static int Core(int cpu) => s_dense[cpu].Core;

        public static int Thread(int cpu) => s_dense[cpu].Thread;

        public static int Cluster(int cpu) => s_dense[cpu].Cluster;

        public static int LastLevelCache(int cpu) => s_dense[cpu].LastLevelCache;

        public static int Node(int cpu) => s_dense[cpu].Node;

        public static ushort Capacity(int cpu) => s_places[cpu].Capacity;

        public static CoreClass Class(int cpu) => s_places[cpu].Class;

        /// <summary>Once every CPU has described itself: dense IDs, capacities and classes.</summary>
        public static void Finalise()
        {
            var count = Cpus.Count;
            for (var i = 0; i < count; i++)
            {
                ref var place = ref s_places[i];
                ref var dense = ref s_dense[i];
                dense.Package = FirstWith(i, Same.Package, out var package) ? s_dense[package].Package : PackageCount++;
                dense.Cluster = FirstWith(i, Same.Cluster, out var cluster) ? s_dense[cluster].Cluster : CountDistinctBefore(i, Same.Cluster);
                dense.Core = FirstWith(i, Same.Core, out var core) ? s_dense[core].Core : CoreCount++;
                dense.Thread = CountBefore(i, Same.Core);
                dense.LastLevelCache = FirstWith(i, Same.LastLevelCache, out var cache) ? s_dense[cache].LastLevelCache : LastLevelCacheCount++;
                dense.Node = (int)place.Node;
                if (!FirstWith(i, Same.Node, out _))
                    NodeCount++;
            }

            ApplyRelativePerformance();
            for (var i = 0; i < count; i++)
            {
                if (s_dense[i].Thread != 0)
                    continue;
                if (s_places[i].Class == CoreClass.Performance)
                    PerformanceCores++;
                else if (s_places[i].Class == CoreClass.Efficiency)
                    EfficiencyCores++;
            }
        }

        /// <summary>"topology: 1 package, 4 cores, 8 threads, 1 node, 1 last-level cache, from CPUID leaf 0xB", and the boot CPU's caches.</summary>
        public static void WriteReport()
        {
            KernelLog.Write("topology: ");
            WriteCount(PackageCount, " package", " packages");
            KernelLog.Write(", ");
            WriteCount(CoreCount, " core", " cores");
            KernelLog.Write(", ");
            WriteCount(Cpus.Count, " thread", " threads");
            KernelLog.Write(", ");
            WriteCount(NodeCount, " node", " nodes");
            KernelLog.Write(", ");
            WriteCount(LastLevelCacheCount, " last-level cache", " last-level caches");
            if (PerformanceCores + EfficiencyCores != 0)
            {
                KernelLog.Write(", hybrid: ");
                KernelLog.WriteDecimal((ulong)PerformanceCores);
                KernelLog.Write(" performance + ");
                KernelLog.WriteDecimal((ulong)EfficiencyCores);
                KernelLog.Write(" efficiency cores");
            }

            ref var boot = ref s_places[Cpus.BootIndex];
            KernelLog.Write(", from ");
            KernelLog.WriteLine(boot.Source ?? "nothing");
            if (boot.CacheCount == 0)
                return;

            KernelLog.Write("caches:");
            for (var i = 0; i < boot.CacheCount; i++)
            {
                KernelLog.Write(i == 0 ? " L" : ", L");
                KernelLog.WriteDecimal(boot.CacheLevel[i]);
                KernelLog.Write(boot.CacheType[i] == CacheTypeData ? "d " : boot.CacheType[i] == CacheTypeInstruction ? "i " : " ");
                KernelLog.WriteSize((ulong)boot.CacheKiB[i] * 1024);
                if (boot.CacheSharedBy[i] > 1)
                {
                    KernelLog.Write(" shared by ");
                    KernelLog.WriteDecimal(boot.CacheSharedBy[i]);
                }
            }

            KernelLog.WriteLine();
        }

        /// <summary>One line per CPU, for the topology scenario.</summary>
        public static void WritePerCpu()
        {
            for (var i = 0; i < Cpus.Count; i++)
            {
                KernelLog.Write("cpu ");
                KernelLog.WriteDecimal((ulong)i);
                KernelLog.Write(": package ");
                KernelLog.WriteDecimal((ulong)Package(i));
                KernelLog.Write(", cluster ");
                KernelLog.WriteDecimal((ulong)Cluster(i));
                KernelLog.Write(", core ");
                KernelLog.WriteDecimal((ulong)Core(i));
                KernelLog.Write(", thread ");
                KernelLog.WriteDecimal((ulong)Thread(i));
                KernelLog.Write(", node ");
                KernelLog.WriteDecimal((ulong)Node(i));
                KernelLog.Write(", LLC ");
                KernelLog.WriteDecimal((ulong)LastLevelCache(i));
                KernelLog.Write(", capacity ");
                KernelLog.WriteDecimal(Capacity(i));
                if (Class(i) != CoreClass.Unknown)
                    KernelLog.Write(Class(i) == CoreClass.Performance ? ", performance" : ", efficiency");
                KernelLog.WriteLine();
            }
        }

        // A scale (capacity-dmips-mhz) sets capacity in proportion to the fastest; an order (AMD's efficiency
        // ranking) only sets the class. All CPUs must report it, and differ, for the machine to count as hybrid.
        private static void ApplyRelativePerformance()
        {
            uint highest = 0, lowest = NoValue;
            for (var i = 0; i < Cpus.Count; i++)
            {
                var value = s_places[i].RelativePerformance;
                if (value == 0)
                    return;
                if (value > highest)
                    highest = value;
                if (value < lowest)
                    lowest = value;
            }

            if (highest == lowest)
                return;

            for (var i = 0; i < Cpus.Count; i++)
            {
                ref var place = ref s_places[i];
                place.Class = place.RelativePerformance == highest ? CoreClass.Performance : CoreClass.Efficiency;
                if (place.RelativePerformanceIsScale)
                {
                    var capacity = place.RelativePerformance * CpuPlace.FullCapacity / highest;
                    place.Capacity = (ushort)(capacity == 0 ? 1 : capacity);
                }
            }
        }

        private enum Same
        {
            Package,
            Cluster,
            Core,
            LastLevelCache,
            Node,
        }

        // The first CPU before `cpu` that shares the given level with it.
        private static bool FirstWith(int cpu, Same level, out int first)
        {
            for (first = 0; first < cpu; first++)
            {
                if (Shares(first, cpu, level))
                    return true;
            }

            return false;
        }

        private static int CountBefore(int cpu, Same level)
        {
            var count = 0;
            for (var i = 0; i < cpu; i++)
            {
                if (Shares(i, cpu, level))
                    count++;
            }

            return count;
        }

        private static int CountDistinctBefore(int cpu, Same level)
        {
            var distinct = 0;
            for (var i = 0; i < cpu; i++)
            {
                if (!FirstWith(i, level, out _))
                    distinct++;
            }

            return distinct;
        }

        // Cores and clusters are only the same within one package.
        private static bool Shares(int a, int b, Same level)
        {
            ref var x = ref s_places[a];
            ref var y = ref s_places[b];
            return level switch
            {
                Same.Package => x.Package == y.Package,
                Same.Cluster => x.Package == y.Package && x.Cluster == y.Cluster,
                Same.Core => x.Package == y.Package && x.Cluster == y.Cluster && x.Core == y.Core,
                Same.LastLevelCache => x.LastLevelCache == y.LastLevelCache,
                _ => x.Node == y.Node,
            };
        }

        private static void WriteCount(int count, string one, string many)
        {
            KernelLog.WriteDecimal((ulong)count);
            KernelLog.Write(count == 1 ? one : many);
        }

        private struct Dense
        {
            public int Package;
            public int Cluster;
            public int Core;
            public int Thread;
            public int LastLevelCache;
            public int Node;
        }
    }
}
