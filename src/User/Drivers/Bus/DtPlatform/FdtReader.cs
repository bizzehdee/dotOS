#nullable enable

using System.Collections.Generic;

namespace DotKernel.Drivers.DtPlatform
{
    /// <summary>One node of a flattened device tree: its name, parent and properties.</summary>
    internal sealed class FdtNode
    {
        private readonly List<string> _names = new List<string>();
        private readonly List<byte[]> _values = new List<byte[]>();

        public FdtNode(string name, FdtNode? parent)
        {
            Name = name;
            Parent = parent;
        }

        public string Name { get; }

        public FdtNode? Parent { get; }

        public void Add(string name, byte[] value)
        {
            _names.Add(name);
            _values.Add(value);
        }

        public byte[]? Property(string name)
        {
            for (var i = 0; i < _names.Count; i++)
            {
                if (_names[i] == name)
                    return _values[i];
            }

            return null;
        }

        public bool Has(string name) => Property(name) != null;

        /// <summary>The property as big-endian 32-bit cells; empty when absent.</summary>
        public uint[] Cells(string name)
        {
            var value = Property(name);
            if (value == null)
                return new uint[0];
            var cells = new uint[value.Length / 4];
            for (var i = 0; i < cells.Length; i++)
                cells[i] = (uint)(value[4 * i] << 24 | value[4 * i + 1] << 16 | value[4 * i + 2] << 8 | value[4 * i + 3]);
            return cells;
        }

        public bool TryCell(string name, out uint cell)
        {
            var cells = Cells(name);
            cell = cells.Length > 0 ? cells[0] : 0;
            return cells.Length > 0;
        }

        /// <summary>The property as NUL-separated strings (<c>compatible</c>); empty when absent.</summary>
        public string[] Strings(string name)
        {
            var value = Property(name);
            var strings = new List<string>();
            if (value == null)
                return strings.ToArray();
            var start = 0;
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] != 0)
                    continue;
                if (i > start)
                {
                    var chars = new char[i - start];
                    for (var j = start; j < i; j++)
                        chars[j - start] = (char)value[j];
                    strings.Add(new string(chars));
                }

                start = i + 1;
            }

            return strings.ToArray();
        }

        public bool IsCompatible(string compatible)
        {
            foreach (var candidate in Strings("compatible"))
            {
                if (candidate == compatible)
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// A flattened device tree (Devicetree Specification 0.4, chapter 5): its header checked, its structure block walked
    /// into nodes, every offset and length checked against the blob. Pure: tested on the host.
    /// </summary>
    internal sealed class FdtReader
    {
        private const uint Magic = 0xD00DFEED;
        private const uint BeginNode = 1;
        private const uint EndNode = 2;
        private const uint Prop = 3;
        private const uint Nop = 4;
        private const uint End = 9;
        private const int HeaderBytes = 40;
        private const int MaxDepth = 32;

        private FdtReader(List<FdtNode> nodes) => Nodes = nodes.ToArray();

        /// <summary>Every node, a parent before its children.</summary>
        public FdtNode[] Nodes { get; }

        public FdtNode? ByPhandle(uint phandle)
        {
            foreach (var node in Nodes)
            {
                if ((node.TryCell("phandle", out var value) || node.TryCell("linux,phandle", out value)) && value == phandle)
                    return node;
            }

            return null;
        }

        /// <summary>The tree in <paramref name="blob"/>; null when it is malformed.</summary>
        public static FdtReader? Open(byte[] blob)
        {
            if (blob.Length < HeaderBytes || U32(blob, 0) != Magic)
                return null;
            var total = U32(blob, 4);
            var structure = U32(blob, 8);
            var strings = U32(blob, 12);
            var stringsSize = U32(blob, 32);
            var structureSize = U32(blob, 36);
            if (total > blob.Length || structure > total || structureSize > total - structure || strings > total || stringsSize > total - strings)
                return null;

            var nodes = new List<FdtNode>();
            var stack = new FdtNode?[MaxDepth];
            var depth = 0;
            var at = (int)structure;
            var end = (int)(structure + structureSize);
            while (at + 4 <= end)
            {
                var token = U32(blob, at);
                at += 4;
                switch (token)
                {
                    case BeginNode:
                    {
                        var nameEnd = at;
                        while (nameEnd < end && blob[nameEnd] != 0)
                            nameEnd++;
                        if (nameEnd >= end || depth == MaxDepth)
                            return null;
                        var node = new FdtNode(Text(blob, at, nameEnd - at), depth > 0 ? stack[depth - 1] : null);
                        nodes.Add(node);
                        stack[depth++] = node;
                        at = Align(nameEnd + 1);
                        break;
                    }

                    case EndNode:
                        if (depth == 0)
                            return null;
                        depth--;
                        break;
                    case Prop:
                    {
                        if (at + 8 > end || depth == 0)
                            return null;
                        var length = U32(blob, at);
                        var nameOffset = U32(blob, at + 4);
                        at += 8;
                        if (length > (uint)(end - at) || nameOffset >= stringsSize)
                            return null;
                        var nameStart = (int)(strings + nameOffset);
                        var nameEnd = nameStart;
                        while (nameEnd < strings + stringsSize && blob[nameEnd] != 0)
                            nameEnd++;
                        var value = new byte[length];
                        for (var i = 0; i < value.Length; i++)
                            value[i] = blob[at + i];
                        stack[depth - 1]!.Add(Text(blob, nameStart, nameEnd - nameStart), value);
                        at = Align(at + (int)length);
                        break;
                    }

                    case Nop:
                        break;
                    case End:
                        return depth == 0 ? new FdtReader(nodes) : null;
                    default:
                        return null;
                }
            }

            return null;
        }

        private static int Align(int offset) => (offset + 3) & ~3;

        private static string Text(byte[] bytes, int start, int length)
        {
            var chars = new char[length];
            for (var i = 0; i < length; i++)
                chars[i] = (char)bytes[start + i];
            return new string(chars);
        }

        private static uint U32(byte[] bytes, int at) =>
            (uint)(bytes[at] << 24 | bytes[at + 1] << 16 | bytes[at + 2] << 8 | bytes[at + 3]);
    }
}
