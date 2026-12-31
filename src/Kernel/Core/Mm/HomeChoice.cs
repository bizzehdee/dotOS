using System;

namespace DotKernel.Core.Mm
{
    /// <summary>
    /// Which node a new address space is at home on (#103): the one with the fewest of them for its CPUs, among those that have
    /// CPUs and at least an eighth of their memory free, or among all with CPUs when none has. Of two that are equal, the one
    /// with the larger share of its memory free. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal static class HomeChoice
    {
        private const ulong EnoughOf = 8;

        /// <param name="nodes">The machine's nodes.</param>
        /// <param name="homes">How many address spaces are at home on each.</param>
        /// <param name="cpus">How many CPUs that take work each has.</param>
        public static int Choose(ref MemoryNodes nodes, ReadOnlySpan<int> homes, ReadOnlySpan<int> cpus)
        {
            var best = MemoryNodes.None;
            var bestHasRoom = false;
            for (var i = 0; i < nodes.NodeCount; i++)
            {
                if (cpus[i] == 0)
                    continue;
                var hasRoom = nodes.ManagedOn(i) != 0 && nodes.FreeOn(i) >= nodes.ManagedOn(i) / EnoughOf;
                if (best != MemoryNodes.None && (hasRoom == bestHasRoom ? !IsBetter(ref nodes, homes, cpus, i, best) : bestHasRoom))
                    continue;
                best = i;
                bestHasRoom = hasRoom;
            }

            return best;
        }

        private static bool IsBetter(ref MemoryNodes nodes, ReadOnlySpan<int> homes, ReadOnlySpan<int> cpus, int candidate, int current)
        {
            var mine = (long)homes[candidate] * cpus[current];
            var other = (long)homes[current] * cpus[candidate];
            return mine != other ? mine < other : FreeShare(ref nodes, candidate) > FreeShare(ref nodes, current);
        }

        // In 1/1024 of its memory.
        private static ulong FreeShare(ref MemoryNodes nodes, int node) =>
            nodes.ManagedOn(node) == 0 ? 0 : nodes.FreeOn(node) * 1024 / nodes.ManagedOn(node);
    }
}
