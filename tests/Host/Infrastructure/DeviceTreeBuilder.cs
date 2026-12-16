using System.Buffers.Binary;
using System.Text;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// Builds a flattened device tree blob (Devicetree Specification v0.4, chapter 5) from nested nodes,
/// with knobs that break one thing at a time for the reader's rejection tests.
/// </summary>
public sealed class DeviceTreeBuilder
{
    private const uint TokenBeginNode = 1;
    private const uint TokenEndNode = 2;
    private const uint TokenProperty = 3;
    private const uint TokenEnd = 9;

    private readonly List<byte> _structure = [];
    private readonly List<byte> _strings = [];
    private readonly Dictionary<string, int> _stringOffsets = new(StringComparer.Ordinal);

    public uint Magic { get; set; } = 0xD00DFEED;

    public uint Version { get; set; } = 17;

    public uint LastCompatibleVersion { get; set; } = 16;

    /// <summary>Added to the true total size written in the header.</summary>
    public int TotalSizeAdjustment { get; set; }

    /// <summary>Replaces the structure block's offset in the header, when set.</summary>
    public uint? StructOffsetOverride { get; set; }

    /// <summary>Replaces the strings block's size in the header, when set.</summary>
    public uint? StringsSizeOverride { get; set; }

    public DeviceTreeBuilder BeginNode(string name)
    {
        Token(TokenBeginNode);
        _structure.AddRange(Encoding.ASCII.GetBytes(name));
        _structure.Add(0);
        Pad();
        return this;
    }

    public DeviceTreeBuilder EndNode()
    {
        Token(TokenEndNode);
        return this;
    }

    public DeviceTreeBuilder Property(string name, byte[] value, uint? nameOffsetOverride = null, uint? lengthOverride = null)
    {
        Token(TokenProperty);
        U32(_structure, lengthOverride ?? (uint)value.Length);
        U32(_structure, nameOffsetOverride ?? NameOffset(name));
        _structure.AddRange(value);
        Pad();
        return this;
    }

    public DeviceTreeBuilder Cell(string name, uint value) => Property(name, BigEndian(value));

    /// <summary>A string or string-list property: each value NUL-terminated.</summary>
    public DeviceTreeBuilder Strings(string name, params string[] values) =>
        Property(name, [.. values.SelectMany(v => Encoding.ASCII.GetBytes(v).Append((byte)0))]);

    /// <summary>The root node holding <c>/cpus</c> with one <c>cpu@N</c> node per hart, each with its ISA list.</summary>
    public static DeviceTreeBuilder WithCpus(params (uint Hart, string[] Extensions)[] harts)
    {
        var builder = new DeviceTreeBuilder().BeginNode("").BeginNode("cpus").Cell("#address-cells", 1).Cell("#size-cells", 0);
        foreach (var (hart, extensions) in harts)
        {
            builder.BeginNode($"cpu@{hart}")
                .Cell("reg", hart)
                .Strings("compatible", "riscv")
                .Strings("riscv,isa-extensions", extensions)
                .BeginNode("interrupt-controller").Cell("#interrupt-cells", 1).EndNode()
                .EndNode();
        }

        return builder.EndNode().EndNode();
    }

    public byte[] Build()
    {
        var structure = new List<byte>(_structure);
        U32(structure, TokenEnd);
        const int headerSize = 40;
        const int reserveMapSize = 16;
        var reserveMapOffset = headerSize;
        var structOffset = reserveMapOffset + reserveMapSize;
        var stringsOffset = structOffset + structure.Count;
        var totalSize = stringsOffset + _strings.Count;

        var blob = new byte[totalSize];
        void Header(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(offset), value);
        Header(0, Magic);
        Header(4, (uint)(totalSize + TotalSizeAdjustment));
        Header(8, StructOffsetOverride ?? (uint)structOffset);
        Header(12, (uint)stringsOffset);
        Header(16, (uint)reserveMapOffset);
        Header(20, Version);
        Header(24, LastCompatibleVersion);
        Header(28, 0);
        Header(32, StringsSizeOverride ?? (uint)_strings.Count);
        Header(36, (uint)structure.Count);
        structure.CopyTo(blob, structOffset);
        _strings.CopyTo(blob, stringsOffset);
        return blob;
    }

    private uint NameOffset(string name)
    {
        if (!_stringOffsets.TryGetValue(name, out var offset))
        {
            offset = _strings.Count;
            _stringOffsets[name] = offset;
            _strings.AddRange(Encoding.ASCII.GetBytes(name));
            _strings.Add(0);
        }

        return (uint)offset;
    }

    private void Token(uint token) => U32(_structure, token);

    private void Pad()
    {
        while (_structure.Count % 4 != 0)
            _structure.Add(0);
    }

    private static byte[] BigEndian(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static void U32(List<byte> target, uint value) => target.AddRange(BigEndian(value));
}
