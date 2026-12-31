using DotKernel.Core.Caps;
using DotKernel.Core.Smp;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// Charges user page tables to the process whose address space they belong to (#38), exactly as they are allocated
    /// and freed. The page-table editor allocates and frees table frames through KernelAddressSpace's callbacks, which
    /// know nothing of address spaces; an address space names its quota here, per CPU, for as long as it holds its lock
    /// (interrupts masked, so the CPU cannot change), and the callbacks charge and refund whatever is named. The node that the
    /// tables are taken from (#103) goes the same way, and so do tables that become empty but may not be given back yet (#240).
    /// </summary>
    internal static class TableCharge
    {
        private static Quota[] s_perCpu;
        private static int[] s_nodes;
        private static HeldTables[] s_held;
        private static bool[] s_isHolding;

        [KernelAllocates]
        public static void Initialise()
        {
            var nodes = new int[Cpus.Count];
            for (var i = 0; i < nodes.Length; i++)
                nodes[i] = MemoryNodes.None;
            s_nodes = nodes;
            s_held = new HeldTables[Cpus.Count];
            s_isHolding = new bool[Cpus.Count];
            s_perCpu = new Quota[Cpus.Count];
        }

        /// <summary>The quota table frames are charged to on this CPU now; null for the kernel's own tables.</summary>
        public static Quota Current => s_perCpu == null ? null : s_perCpu[Cpus.CurrentIndex];

        /// <summary>The node to take a table frame from: the address space's, or this CPU's for the kernel's own tables.</summary>
        public static int Node
        {
            get
            {
                var node = s_perCpu == null ? MemoryNodes.None : s_nodes[Cpus.CurrentIndex];
                return node == MemoryNodes.None ? HomeNodes.Here : node;
            }
        }

        /// <summary>
        /// Under an address space's lock: charge tables to <paramref name="quota"/> (null: to nothing) and take them from
        /// <paramref name="node"/> until <see cref="End"/>.
        /// </summary>
        public static void Begin(Quota quota, int node)
        {
            if (s_perCpu == null)
                return;
            s_perCpu[Cpus.CurrentIndex] = quota;
            s_nodes[Cpus.CurrentIndex] = node;
        }

        public static void End()
        {
            if (s_perCpu == null)
                return;
            s_perCpu[Cpus.CurrentIndex] = null;
            s_nodes[Cpus.CurrentIndex] = MemoryNodes.None;
        }

        /// <summary>As <see cref="Begin"/>, but tables that become empty are kept until <see cref="EndHolding"/> hands them over.</summary>
        public static void BeginHolding(Quota quota, int node)
        {
            Begin(quota, node);
            if (s_perCpu != null)
                s_isHolding[Cpus.CurrentIndex] = true;
        }

        /// <summary>The tables that became empty, for <see cref="KernelAddressSpace.FreeTables"/> once no CPU can go through them.</summary>
        public static HeldTables EndHolding()
        {
            End();
            if (s_perCpu == null)
                return default;
            var held = s_held[Cpus.CurrentIndex];
            s_held[Cpus.CurrentIndex] = default;
            s_isHolding[Cpus.CurrentIndex] = false;
            return held;
        }

        /// <summary>Whether <paramref name="table"/> was kept, and is not to be given back now.</summary>
        public static bool TryHold(in PageTableMemory memory, ulong table)
        {
            if (s_perCpu == null || !s_isHolding[Cpus.CurrentIndex])
                return false;
            s_held[Cpus.CurrentIndex].Add(memory, table);
            return true;
        }
    }
}
