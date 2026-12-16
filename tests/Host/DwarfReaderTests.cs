using DotKernel.Hal.Dwarf;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class DwarfReaderTests
{
    [Theory]
    [InlineData(new byte[] { 0x02 }, 2UL)]
    [InlineData(new byte[] { 0x7F }, 127UL)]
    [InlineData(new byte[] { 0x80, 0x01 }, 128UL)]
    [InlineData(new byte[] { 0xE5, 0x8E, 0x26 }, 624485UL)]
    [InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 }, ulong.MaxValue)]
    public void Uleb128DecodesEveryLength(byte[] bytes, ulong expected)
    {
        using var buffer = Load(bytes);
        var reader = new DwarfReader(buffer.Pointer, buffer.End);

        Assert.True(reader.TryReadUleb128(out var value));
        Assert.Equal(expected, value);
        Assert.True(reader.AtEnd);
    }

    [Theory]
    [InlineData(new byte[] { 0x02 }, 2L)]
    [InlineData(new byte[] { 0x7E }, -2L)]
    [InlineData(new byte[] { 0x7F }, -1L)]
    [InlineData(new byte[] { 0x80, 0x7F }, -128L)]
    [InlineData(new byte[] { 0xFF, 0x00 }, 127L)]
    [InlineData(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x7F }, long.MinValue)]
    public void Sleb128DecodesSignedValues(byte[] bytes, long expected)
    {
        using var buffer = Load(bytes);
        var reader = new DwarfReader(buffer.Pointer, buffer.End);

        Assert.True(reader.TryReadSleb128(out var value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Leb128LongerThanTenBytesIsRejected()
    {
        using var buffer = Load([0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x00]);
        var unsignedReader = new DwarfReader(buffer.Pointer, buffer.End);
        var signedReader = new DwarfReader(buffer.Pointer, buffer.End);

        Assert.False(unsignedReader.TryReadUleb128(out _));
        Assert.False(signedReader.TryReadSleb128(out _));
    }

    [Fact]
    public void Leb128RunningOffTheEndIsRejected()
    {
        using var buffer = Load([0x80, 0x80]);
        var reader = new DwarfReader(buffer.Pointer, buffer.End);

        Assert.False(reader.TryReadUleb128(out _));
    }

    [Fact]
    public void FixedSizeReadsPastTheEndFailWithoutMoving()
    {
        using var buffer = Load([1, 2, 3]);
        var reader = new DwarfReader(buffer.Pointer, buffer.End);

        Assert.False(reader.TryReadU32(out _));
        Assert.Equal((ulong)3, reader.Remaining);
        Assert.True(reader.TryReadU16(out var value));
        Assert.Equal(0x0201, value);
        Assert.False(reader.TrySkip(2));
        Assert.True(reader.TrySkip(1));
        Assert.False(reader.TryReadU8(out _));
    }

    [Theory]
    [InlineData((byte)0x00, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0x80 }, 0x8000_0000_0000_0001UL)]
    [InlineData((byte)0x04, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0x80 }, 0x8000_0000_0000_0001UL)]
    [InlineData((byte)0x0C, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, ulong.MaxValue)]
    [InlineData((byte)0x03, new byte[] { 0xFE, 0xFF, 0xFF, 0xFF }, 0xFFFF_FFFEUL)]
    [InlineData((byte)0x0B, new byte[] { 0xFE, 0xFF, 0xFF, 0xFF }, 0xFFFF_FFFF_FFFF_FFFEUL)]
    [InlineData((byte)0x02, new byte[] { 0xFE, 0xFF }, 0xFFFEUL)]
    [InlineData((byte)0x0A, new byte[] { 0xFE, 0xFF }, 0xFFFF_FFFF_FFFF_FFFEUL)]
    [InlineData((byte)0x01, new byte[] { 0x80, 0x01 }, 128UL)]
    [InlineData((byte)0x09, new byte[] { 0x7F }, ulong.MaxValue)]
    public void EncodedPointersReadInEachSupportedFormat(byte encoding, byte[] bytes, ulong expected)
    {
        using var buffer = Load(bytes);
        var reader = new DwarfReader(buffer.Pointer, buffer.End);

        Assert.True(reader.TryReadEncoded(encoding, out var value));
        Assert.Equal(expected, value);
        Assert.True(reader.AtEnd);
    }

    [Fact]
    public void PcRelativePointersAreRelativeToTheirOwnField()
    {
        using var buffer = Load([0, 0, 0xF0, 0xFF, 0xFF, 0xFF]);
        var reader = new DwarfReader(buffer.Pointer, buffer.End);
        Assert.True(reader.TrySkip(2));

        Assert.True(reader.TryReadEncoded(EhFrameBuilder.PcRelSdata4, out var value));
        Assert.Equal(buffer.Address + 2 - 16, value);
    }

    [Theory]
    [InlineData((byte)0xFF)]   // omit
    [InlineData((byte)0x33)]   // datarel udata4
    [InlineData((byte)0x23)]   // textrel udata4
    [InlineData((byte)0x53)]   // aligned
    [InlineData((byte)0x05)]   // no such format
    public void UnsupportedEncodingsAreRejected(byte encoding)
    {
        using var buffer = Load(new byte[8]);
        var reader = new DwarfReader(buffer.Pointer, buffer.End);

        Assert.False(reader.TryReadEncoded(encoding, out _));
    }

    private static NativeBuffer Load(byte[] bytes)
    {
        var buffer = new NativeBuffer(bytes.Length);
        buffer.Write(bytes);
        return buffer;
    }
}
