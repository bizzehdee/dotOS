using DotKernel.Core.Caps;
using DotKernel.Core.Mm;
using DotKernel.Core.Sched;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// The root quotas of the programs the kernel starts itself (#38): Init, and the test scenarios' programs. Every other
    /// process's quota is carved from one of these. The kernel keeps back a reserve that no quota can reach, for its own
    /// structures and for the heap overhead fixed charges do not cover (Charges).
    /// </summary>
    internal static class QuotaPolicy
    {
        public const ulong RootThreads = 1024;
        public const uint RootWeight = Weights.NiceZero;
        private const ulong ReserveDivisor = 16;
        private const ulong MinimumReserveBytes = 16UL * 1024 * 1024;

        /// <summary>Free memory less the kernel's reserve: 1/16 of managed memory, at least 16 MiB.</summary>
        public static ulong RootMemoryBytes()
        {
            var free = PhysicalMemory.FreeFrames * Charges.PageBytes;
            var reserve = PhysicalMemory.ManagedFrames * Charges.PageBytes / ReserveDivisor;
            if (reserve < MinimumReserveBytes)
                reserve = MinimumReserveBytes;
            return free > reserve ? free - reserve : 0;
        }

        /// <summary>A root quota for <paramref name="process"/>: <paramref name="memory"/> bytes and <paramref name="threads"/>, with its table's present limit.</summary>
        [KernelAllocates]
        public static Quota CreateRoot(Process process, ulong memory, ulong threads) =>
            Quota.CreateRoot(memory, threads, process.Capabilities, Scheduler.CreateGroup(process.Name, RootWeight));
    }
}
