namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>Builds little-endian binary data for the parsers under test.</summary>
public sealed class ByteWriter
{
    private readonly List<byte> _bytes = [];

    public int Length => _bytes.Count;

    public ByteWriter U8(byte value)
    {
        _bytes.Add(value);
        return this;
    }

    public ByteWriter U16(ushort value) => U8((byte)value).U8((byte)(value >> 8));

    public ByteWriter U32(uint value) => U16((ushort)value).U16((ushort)(value >> 16));

    public ByteWriter U64(ulong value) => U32((uint)value).U32((uint)(value >> 32));

    public ByteWriter Bytes(params byte[] values)
    {
        _bytes.AddRange(values);
        return this;
    }

    public ByteWriter Zeros(int count) => Bytes(new byte[count]);

    public ByteWriter Uleb128(ulong value)
    {
        do
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            U8(value != 0 ? (byte)(b | 0x80) : b);
        }
        while (value != 0);
        return this;
    }

    public ByteWriter Sleb128(long value)
    {
        while (true)
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            var done = (value == 0 && (b & 0x40) == 0) || (value == -1 && (b & 0x40) != 0);
            U8(done ? b : (byte)(b | 0x80));
            if (done)
                return this;
        }
    }

    public ByteWriter Ascii(string text)
    {
        foreach (var c in text)
            U8((byte)c);
        return this;
    }

    /// <summary>Overwrites four bytes at <paramref name="offset"/>, for lengths known only later.</summary>
    public void PatchU32(int offset, uint value)
    {
        for (var i = 0; i < 4; i++)
            _bytes[offset + i] = (byte)(value >> (8 * i));
    }

    public byte[] ToArray() => [.. _bytes];
}
