using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Sched
{
    /// <summary>What placement and balancing know of one CPU (#26): whether it can take work, how busy it is, and where it sits.</summary>
    internal struct CpuView
    {
        public bool Online;

        /// <summary>Running its idle thread with nothing queued.</summary>
        public bool Idle;

        /// <summary>Its run queue's load (fixed-point weights).</summary>
        public long Load;

        /// <summary>Runnable entities, the running one included.</summary>
        public int Count;

        /// <summary>Dense IDs from the topology table: CPUs with the same core are SMT siblings.</summary>
        public int Core;

        /// <summary>When a thread last came or went to take turns (#232).</summary>
        public long TurnAt;

        public int LastLevelCache;

        public int Node;

        public CoreClass Class;
    }
}
