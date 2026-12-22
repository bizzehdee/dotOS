#nullable enable
using System.Collections.Generic;

namespace DotKernel.ShellSubsystem
{
    /// <summary>One device node, as Device reports it.</summary>
    internal sealed class DeviceNode
    {
        public DeviceNode(ulong id, ulong parent, string matchKey, string driver, string name)
        {
            Id = id;
            Parent = parent;
            MatchKey = matchKey;
            Driver = driver;
            Name = name;
        }

        public ulong Id { get; }

        public ulong Parent { get; }

        public string MatchKey { get; }

        public string Driver { get; }

        public string Name { get; }
    }

    /// <summary>
    /// Device nodes as an indented tree (#149), a line each: the match key, the driver bound to it or <c>-</c>, and the name it
    /// is published under. The nodes come from separate calls, so one whose parent has gone is shown at the top, and each is
    /// shown once whatever the parents say. Pure: tested on the host.
    /// </summary>
    internal static class DeviceTree
    {
        private const int DriverColumn = 34;

        public static string[] Lines(IReadOnlyList<DeviceNode> nodes)
        {
            var lines = new List<string>();
            var shown = new bool[nodes.Count];
            for (var i = 0; i < nodes.Count; i++)
            {
                if (IndexOf(nodes, nodes[i].Parent) < 0)
                    Add(nodes, i, 0, shown, lines);
            }

            // Only nodes that are each other's ancestors are left, which no honest report holds.
            for (var i = 0; i < nodes.Count; i++)
                Add(nodes, i, 0, shown, lines);
            return lines.ToArray();
        }

        private static void Add(IReadOnlyList<DeviceNode> nodes, int index, int depth, bool[] shown, List<string> lines)
        {
            if (shown[index])
                return;
            shown[index] = true;
            var node = nodes[index];
            var line = new string(' ', depth * 2) + node.MatchKey;
            line += new string(' ', line.Length < DriverColumn ? DriverColumn - line.Length : 1);
            line += node.Driver.Length == 0 ? "-" : node.Driver;
            lines.Add(node.Name.Length == 0 ? line : line + " (" + node.Name + ")");
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].Parent == node.Id)
                    Add(nodes, i, depth + 1, shown, lines);
            }
        }

        private static int IndexOf(IReadOnlyList<DeviceNode> nodes, ulong id)
        {
            for (var i = 0; id != 0 && i < nodes.Count; i++)
            {
                if (nodes[i].Id == id)
                    return i;
            }

            return -1;
        }
    }
}
