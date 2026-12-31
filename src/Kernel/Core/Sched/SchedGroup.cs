using System.Threading;

namespace DotKernel.Core.Sched
{
    /// <summary>
    /// A scheduling group (plan §2, "Fair between applications"): a domain whose threads share its weight.
    /// Each runnable thread's effective weight is <c>group weight × thread weight / the group's runnable
    /// weight on every CPU</c>, so the group's threads together carry the group's weight however many there
    /// are and wherever they run (Linux's "smp" share formula, flattened as in Linux v7.3).
    /// </summary>
    internal sealed class SchedGroup
    {
        private long _runnableWeight;
        private long _runTime;

        public SchedGroup(string name, uint weight)
        {
            Name = name;
            Weight = weight;
        }

        public string Name { get; }

        /// <summary>The group's weight, 1024 for a nice-0 share.</summary>
        public uint Weight { get; set; }

        /// <summary>The NUMA node, as the topology names it, that its threads run on while there is room (#103); -1 for none.</summary>
        public int HomeNode { get; set; } = -1;

        /// <summary>Σ weights of its runnable fair threads on every CPU; changed under each CPU's own queue lock.</summary>
        public long RunnableWeight => HalCpu.LoadAcquire(ref _runnableWeight);

        /// <summary>Nanoseconds its threads have run.</summary>
        public long RunTime => HalCpu.LoadAcquire(ref _runTime);

        internal void AddRunnable(long weight) => Interlocked.Add(ref _runnableWeight, weight);

        internal void AddRunTime(long nanoseconds) => Interlocked.Add(ref _runTime, nanoseconds);
    }
}
