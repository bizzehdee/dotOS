using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.DeviceTree
{
    /// <summary>
    /// A CPU's place from a device tree (#25; dt-schema <c>cpu-map.yaml</c>, <c>cpu.yaml</c>, Linux
    /// <c>cpu-capacity.txt</c>): <c>/cpus/cpu-map</c> holds <c>socketN</c> or <c>clusterN</c> nodes, clusters
    /// may nest, a <c>coreN</c> holds <c>threadN</c> nodes or a <c>cpu</c> phandle, and a <c>threadN</c> a
    /// <c>cpu</c> phandle. IDs are the nodes' offsets in the tree, unique; the kernel renumbers them. The
    /// CPU's <c>numa-node-id</c> and <c>capacity-dmips-mhz</c> come from its own node.
    /// </summary>
    internal static class CpuMap
    {
        private const int MaxChildren = 4096;
        private const int MaxNesting = 8;

        /// <summary>
        /// Fills <paramref name="place"/> for the CPU whose node is <paramref name="cpu"/>. False when the tree
        /// has no usable <c>cpu-map</c> naming it; the NUMA node and relative performance are filled either way.
        /// </summary>
        public static bool TryDescribe(FlattenedDeviceTree tree, DeviceTreeNode cpu, ref CpuPlace place)
        {
            if (tree.TryReadCell(cpu, "numa-node-id", 0, out var node))
                place.Node = node;
            if (tree.TryReadCell(cpu, "capacity-dmips-mhz", 0, out var capacity) && AllCpusHaveCapacity(tree))
            {
                place.RelativePerformance = capacity;
                place.RelativePerformanceIsScale = true;
            }

            if (!tree.TryReadCell(cpu, "phandle", 0, out var phandle)
                || !tree.TryFindTopLevelNode("cpus", out var cpus)
                || !tree.TryFindChild(cpus, "cpu-map", out var map))
                return false;

            var found = new Found();
            for (var i = 0; i < MaxChildren && tree.TryGetChild(map, i, out var child, out var name); i++)
            {
                var isSocket = name.IsNumbered("socket", out _);
                if (!isSocket && !name.IsNumbered("cluster", out _))
                    continue;
                // Without sockets, the machine is one package and the top-level clusters are clusters.
                var package = isSocket ? child.BodyOffset : map.BodyOffset;
                if (SearchCluster(tree, child, phandle, package, isSocket ? package : child.BodyOffset, 0, ref found))
                {
                    place.Package = found.Package;
                    place.Cluster = found.Cluster;
                    place.Core = found.Core;
                    place.Thread = found.Thread;
                    place.LastLevelCache = found.Package;
                    place.Source = "cpu-map";
                    return true;
                }
            }

            return false;
        }

        // A socket or cluster: holds clusters (recurse) or cores.
        private static bool SearchCluster(FlattenedDeviceTree tree, DeviceTreeNode container, uint phandle, uint package, uint cluster, int nesting, ref Found found)
        {
            if (nesting > MaxNesting)
                return false;
            for (var i = 0; i < MaxChildren && tree.TryGetChild(container, i, out var child, out var name); i++)
            {
                if (name.IsNumbered("cluster", out _))
                {
                    if (SearchCluster(tree, child, phandle, package, child.BodyOffset, nesting + 1, ref found))
                        return true;
                }
                else if (name.IsNumbered("core", out _))
                {
                    if (SearchCore(tree, child, phandle, ref found))
                    {
                        found.Package = package;
                        found.Cluster = cluster;
                        found.Core = child.BodyOffset;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool SearchCore(FlattenedDeviceTree tree, DeviceTreeNode core, uint phandle, ref Found found)
        {
            if (tree.TryReadCell(core, "cpu", 0, out var direct))
            {
                found.Thread = 0;
                return direct == phandle;
            }

            for (var i = 0; i < MaxChildren && tree.TryGetChild(core, i, out var child, out var name); i++)
            {
                if (name.IsNumbered("thread", out var thread) && tree.TryReadCell(child, "cpu", 0, out var target) && target == phandle)
                {
                    found.Thread = (uint)thread;
                    return true;
                }
            }

            return false;
        }

        // capacity-dmips-mhz is all or nothing: if any CPU lacks it, none is used.
        private static bool AllCpusHaveCapacity(FlattenedDeviceTree tree)
        {
            if (!tree.TryFindTopLevelNode("cpus", out var cpus))
                return false;
            for (var i = 0; i < MaxChildren && tree.TryGetChild(cpus, i, out var child, out var name); i++)
            {
                if (name.IsCpu && !tree.TryReadCell(child, "capacity-dmips-mhz", 0, out _))
                    return false;
            }

            return true;
        }

        private struct Found
        {
            public uint Package;
            public uint Cluster;
            public uint Core;
            public uint Thread;
        }
    }
}
