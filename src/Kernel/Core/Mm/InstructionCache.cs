using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// Makes code written into frames visible to instruction fetch on every CPU, before user code can run it (#116). arm64 and
    /// riscv64 do not keep the two coherent: without this, a CPU may run what a reused frame held before. The code is always
    /// written while no executable mapping of its frames exists (W^X), so this runs once, before that mapping is made or, in a
    /// space that has never run, before it first runs. It waits for other CPUs, so no lock may be held.
    /// </summary>
    internal static unsafe class InstructionCache
    {
        private const ulong PageBytes = UserRange.PageBytes;

        private static long s_synchronisations;

        /// <summary>How many times code was made visible, for the user-spawn test scenario.</summary>
        public static long Synchronisations => HalCpu.LoadAcquire(ref s_synchronisations);

        public static void Synchronise(PhysAddr[] frames)
        {
            for (var i = 0; i < frames.Length; i++)
                Clean(frames[i]);
            Finish();
        }

        /// <summary>The same for the <paramref name="pages"/> from <paramref name="start"/> in a space that has not run yet; false when one is not mapped.</summary>
        public static bool Synchronise(AddressSpace space, VirtAddr start, ulong pages)
        {
            for (ulong i = 0; i < pages; i++)
            {
                if (!space.Translate(new VirtAddr(start.Value + i * PageBytes), out var frame, out _))
                    return false;
                Clean(frame);
            }

            Finish();
            return true;
        }

        private static void Clean(PhysAddr frame) => HalMmu.CleanInstructions((ulong)PhysicalMemory.Map(frame), PageBytes);

        private static void Finish()
        {
            TlbShootdown.SynchroniseInstructions();
            System.Threading.Interlocked.Add(ref s_synchronisations, 1);
        }
    }
}
