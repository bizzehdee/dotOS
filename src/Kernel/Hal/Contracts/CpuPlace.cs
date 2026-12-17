namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// Where one CPU sits (#25), for the scheduler's placement. IDs are unique machine-wide but not dense:
    /// CPUs with the same package, cluster and core are SMT siblings; CPUs with the same
    /// <see cref="LastLevelCache"/> share their last-level cache. The caches are this CPU's, nearest first.
    /// </summary>
    internal unsafe struct CpuPlace
    {
        public const int MaxCaches = 4;

        /// <summary>Full capacity: every core of a machine that is not hybrid, and its fastest class otherwise.</summary>
        public const ushort FullCapacity = 1024;

        public uint Package;
        public uint Cluster;
        public uint Core;
        public uint Thread;
        public uint LastLevelCache;
        public uint Node;

        /// <summary>1 to <see cref="FullCapacity"/>: how much work this core does compared with the fastest.</summary>
        public ushort Capacity;

        public CoreClass Class;

        /// <summary>
        /// What the platform says about this core's speed relative to the others, 0 when nothing: the DT's
        /// <c>capacity-dmips-mhz</c> (a scale, <see cref="RelativePerformanceIsScale"/>) or AMD's
        /// PwrEfficiencyRanking + 1 (an order only). The kernel turns it into <see cref="Capacity"/> and
        /// <see cref="Class"/> once every CPU is described.
        /// </summary>
        public uint RelativePerformance;

        public bool RelativePerformanceIsScale;

        /// <summary>Where the IDs came from, for the report ("CPUID leaf 0xB", "PPTT", "cpu-map", "MPIDR").</summary>
        public string Source;

        public int CacheCount;
        public fixed byte CacheLevel[MaxCaches];

        /// <summary>1 data, 2 instruction, 3 unified.</summary>
        public fixed byte CacheType[MaxCaches];

        public fixed uint CacheKiB[MaxCaches];
        public fixed ushort CacheLineBytes[MaxCaches];

        /// <summary>How many logical CPUs share the cache, 0 when the platform does not say.</summary>
        public fixed ushort CacheSharedBy[MaxCaches];

        public void AddCache(byte level, byte type, uint kib, ushort lineBytes, ushort sharedBy)
        {
            if (CacheCount == MaxCaches)
                return;
            CacheLevel[CacheCount] = level;
            CacheType[CacheCount] = type;
            CacheKiB[CacheCount] = kib;
            CacheLineBytes[CacheCount] = lineBytes;
            CacheSharedBy[CacheCount] = sharedBy;
            CacheCount++;
        }
    }
}
