using DotKernel.Hal.Acpi;

namespace DotKernel.Core.Mm
{
    /// <summary>Fills <see cref="MemoryNodes"/> from the ACPI tables (#103). A device tree is of no use: the boot loader takes the
    /// memory nodes out of it. Pure: compiled into the kernel and into tests/Host.</summary>
    internal static unsafe class NodeTables
    {
        public static void ReadMemory(Srat srat, ref MemoryNodes nodes)
        {
            uint offset = 0;
            while (srat.TryGetMemory(ref offset, out var address, out var bytes, out var node))
                nodes.AddMemory(address, bytes, node);
        }

        /// <summary>After every node is known, those of the CPUs included.</summary>
        public static void ReadDistances(Slit slit, ref MemoryNodes nodes)
        {
            for (var from = 0; from < nodes.NodeCount; from++)
            {
                for (var to = 0; to < nodes.NodeCount; to++)
                {
                    if (slit.TryGetDistance(nodes.IdOf(from), nodes.IdOf(to), out var distance))
                        nodes.SetDistance(from, to, distance);
                }
            }
        }
    }
}
