using DotKernel.Core.Caps;
using DotKernel.Core.Smp;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// Charges user page tables to the process whose address space they belong to (#38), exactly as they are allocated
    /// and freed. The page-table editor allocates and frees table frames through KernelAddressSpace's callbacks, which
    /// know nothing of address spaces; an address space names its quota here, per CPU, for as long as it holds its lock
    /// (interrupts masked, so the CPU cannot change), and the callbacks charge and refund whatever is named.
    /// </summary>
    internal static class TableCharge
    {
        private static Quota[] s_perCpu;

        [KernelAllocates]
        public static void Initialise() => s_perCpu = new Quota[Cpus.Count];

        /// <summary>The quota table frames are charged to on this CPU now; null for the kernel's own tables.</summary>
        public static Quota Current => s_perCpu == null ? null : s_perCpu[Cpus.CurrentIndex];

        /// <summary>Under an address space's lock: charge tables to <paramref name="quota"/> (null: to nothing) until <see cref="End"/>.</summary>
        public static void Begin(Quota quota)
        {
            if (s_perCpu != null)
                s_perCpu[Cpus.CurrentIndex] = quota;
        }

        public static void End()
        {
            if (s_perCpu != null)
                s_perCpu[Cpus.CurrentIndex] = null;
        }
    }
}
