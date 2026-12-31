using DotKernel.Core.Boot;
using DotKernel.Core.Debug;
using DotKernel.Core.Smp;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Hal.Acpi;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// The machine's NUMA nodes (#103): finds them in the ACPI tables once every CPU is described, gives the frame allocator what it needs to prefer
    /// one, and gives each address space the node it is at home on. A machine with one node has none here, and nothing is preferred.
    /// </summary>
    internal static unsafe class HomeNodes
    {
        private static SpinLock s_lock;

        // By node number: how many address spaces are at home there. By CPU: its node's number.
        private static int[] s_homes;
        private static int[] s_cpuNodes;
        private static uint[] s_ids;

        /// <summary>The nodes with memory or CPUs; 0 when there is only one.</summary>
        public static int Count => s_ids == null ? 0 : s_ids.Length;

        /// <summary>The number of the node this CPU is on, for memory of the kernel's own; it may be another's a moment later.</summary>
        public static int Here => s_cpuNodes == null ? MemoryNodes.None : s_cpuNodes[Cpus.CurrentIndex];

        /// <summary>The firmware's id of a node, as the topology has it; -1 for no node.</summary>
        public static int IdOf(int node) => node == MemoryNodes.None ? MemoryNodes.None : (int)s_ids[node];

        /// <summary>After the topology is known and before any process: reads the firmware's tables.</summary>
        [KernelAllocates]
        public static void Initialise()
        {
            var nodes = default(MemoryNodes);
            Read(ref nodes);
            if (nodes.NodeCount < 2)
                return;

            var ids = new uint[nodes.NodeCount];
            for (var i = 0; i < ids.Length; i++)
                ids[i] = nodes.IdOf(i);
            var cpuNodes = new int[Cpus.Count];
            for (var i = 0; i < cpuNodes.Length; i++)
                cpuNodes[i] = nodes.IndexOf((uint)Topology.Node(i));
            s_homes = new int[ids.Length];
            s_ids = ids;
            PhysicalMemory.SetNodes(in nodes);
            s_cpuNodes = cpuNodes;
            if (nodes.Refused != 0)
            {
                KernelLog.Write("nodes: ");
                KernelLog.WriteDecimal((ulong)nodes.Refused);
                KernelLog.WriteLine(" of the firmware's entries refused (empty, overlapping or too many)");
            }
        }

        /// <summary>"node 0: 511 MiB free of 512 MiB" for each; nothing on a machine with one.</summary>
        public static void WriteReport()
        {
            for (var i = 0; i < Count; i++)
            {
                PhysicalMemory.CountOn(i, out var free, out var managed);
                KernelLog.Write("node ");
                KernelLog.WriteDecimal(s_ids[i]);
                KernelLog.Write(": ");
                KernelLog.WriteSize(free * Hal.Contracts.PhysAddr.FrameSize);
                KernelLog.Write(" free of ");
                KernelLog.WriteSize(managed * Hal.Contracts.PhysAddr.FrameSize);
                KernelLog.WriteLine();
            }
        }

        /// <summary>A home for a new address space; <see cref="MemoryNodes.None"/> on a machine with one node.</summary>
        public static int Take()
        {
            if (s_homes == null)
                return MemoryNodes.None;
            var cpus = stackalloc int[MemoryNodes.MaxNodes];
            for (var i = 0; i < MemoryNodes.MaxNodes; i++)
                cpus[i] = 0;
            for (var i = 0; i < s_cpuNodes.Length; i++)
            {
                if (s_cpuNodes[i] != MemoryNodes.None && Scheduler.IsWorking(i))
                    cpus[s_cpuNodes[i]]++;
            }

            var state = SpinLock.Acquire(ref s_lock);
            var node = PhysicalMemory.ChooseHome(s_homes, new System.ReadOnlySpan<int>(cpus, MemoryNodes.MaxNodes));
            if (node != MemoryNodes.None)
                s_homes[node]++;
            SpinLock.Release(ref s_lock, state);
            return node;
        }

        /// <summary>An address space with this home is gone.</summary>
        public static void Leave(int node)
        {
            if (node == MemoryNodes.None)
                return;
            var state = SpinLock.Acquire(ref s_lock);
            s_homes[node]--;
            SpinLock.Release(ref s_lock, state);
        }

        private static void Read(ref MemoryNodes nodes)
        {
            if (FirmwareTables.TryOpenAcpi(out var acpi, out _) && acpi.TryFind(Srat.Signature, out var table, out var length)
                && Srat.TryRead(table, length, out var srat))
                NodeTables.ReadMemory(srat, ref nodes);
            if (nodes.NodeCount == 0)
            {
                if (Topology.NodeCount > 1)
                    KernelLog.WriteLine("nodes: which memory is on which is not known");
                return;
            }

            AddCpus(ref nodes);
            if (acpi.TryFind(Slit.Signature, out table, out length) && Slit.TryRead(table, length, out var slit))
                NodeTables.ReadDistances(slit, ref nodes);
            nodes.Finish();
        }

        // Some may have CPUs and no memory.
        private static void AddCpus(ref MemoryNodes nodes)
        {
            for (var i = 0; i < Cpus.Count; i++)
                nodes.AddNode((uint)Topology.Node(i));
        }
    }
}
