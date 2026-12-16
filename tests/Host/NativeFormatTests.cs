using DotKernel.Core.Rt;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class NativeFormatTests
{
    [Theory]
    [InlineData(0u, 1)]
    [InlineData(127u, 1)]
    [InlineData(128u, 2)]
    [InlineData(16_383u, 2)]
    [InlineData(16_384u, 3)]
    [InlineData(2_097_151u, 3)]
    [InlineData(2_097_152u, 4)]
    [InlineData(268_435_455u, 4)]
    [InlineData(268_435_456u, 5)]
    [InlineData(0xFFFF_FFFFu, 5)]
    public void DecodesUnsignedIntegersOfEveryLength(uint value, int length)
    {
        var bytes = NativeFormatWriter.Unsigned(value);
        Assert.Equal(length, bytes.Length);
        fixed (byte* data = bytes)
        {
            var reader = new NativeFormat(data, (uint)bytes.Length);
            Assert.True(reader.TryDecodeUnsigned(0, out var decoded, out var next));
            Assert.Equal(value, decoded);
            Assert.Equal((uint)length, next);
        }
    }

    [Theory]
    [InlineData(128u)]
    [InlineData(16_384u)]
    [InlineData(2_097_152u)]
    [InlineData(268_435_456u)]
    public void RefusesAnUnsignedIntegerCutShort(uint value)
    {
        var bytes = NativeFormatWriter.Unsigned(value);
        fixed (byte* data = bytes)
        {
            var reader = new NativeFormat(data, (uint)bytes.Length - 1);
            Assert.False(reader.TryDecodeUnsigned(0, out _, out _));
        }
    }

    [Fact]
    public void RefusesAnUnsignedIntegerWithAnUnknownLength()
    {
        byte[] bytes = [0x1F, 0, 0, 0, 0, 0];
        fixed (byte* data = bytes)
            Assert.False(new NativeFormat(data, (uint)bytes.Length).TryDecodeUnsigned(0, out _, out _));
    }

    [Fact]
    public void FindsEveryElementOfAFullArray()
    {
        var entries = Enumerable.Range(0, 40).ToDictionary(i => i, i => NativeFormatWriter.Unsigned((uint)(1000 + i)));
        var blob = NativeFormatWriter.Array(40, entries);
        fixed (byte* data = blob)
        {
            var reader = new NativeFormat(data, (uint)blob.Length);
            for (uint i = 0; i < 40; i++)
            {
                Assert.True(reader.TryGetArrayElement(0, i, out var element), $"element {i}");
                Assert.True(reader.TryDecodeUnsigned(element, out var value, out _));
                Assert.Equal(1000 + i, value);
            }

            Assert.False(reader.TryGetArrayElement(0, 40, out _));
        }
    }

    [Fact]
    public void FindsOnlyThePresentElementsOfASparseArray()
    {
        int[] present = [0, 5, 6, 15, 16, 31, 33, 47];
        var entries = present.ToDictionary(i => i, i => NativeFormatWriter.Unsigned((uint)i * 3));
        var blob = NativeFormatWriter.Array(48, entries);
        fixed (byte* data = blob)
        {
            var reader = new NativeFormat(data, (uint)blob.Length);
            for (uint i = 0; i < 48; i++)
            {
                var found = reader.TryGetArrayElement(0, i, out var element);
                Assert.Equal(present.Contains((int)i), found);
                if (found)
                {
                    Assert.True(reader.TryDecodeUnsigned(element, out var value, out _));
                    Assert.Equal(i * 3, value);
                }
            }
        }
    }

    [Fact]
    public void UsesWiderBlockOffsetsWhenBlocksAreLarge()
    {
        // 300-byte payloads push the later blocks' offsets past what a byte can hold.
        var entries = new Dictionary<int, byte[]>();
        for (var i = 0; i < 64; i += 16)
            entries[i] = [.. NativeFormatWriter.Unsigned((uint)i), .. new byte[300]];
        var blob = NativeFormatWriter.Array(64, entries);
        fixed (byte* data = blob)
        {
            var reader = new NativeFormat(data, (uint)blob.Length);
            Assert.True(reader.TryDecodeUnsigned(0, out var header, out _));
            Assert.Equal(1u, header & 3);
            Assert.True(reader.TryGetArrayElement(0, 48, out var element));
            Assert.True(reader.TryDecodeUnsigned(element, out var value, out _));
            Assert.Equal(48u, value);
        }
    }

    [Fact]
    public void ACellWithoutItsOwnEntryUsesTheNearestEntryBeforeIt()
    {
        // ILC stores an entry for the first cell of each target method only: cells 0-2 call one method,
        // cells 3-4 another.
        var entries = new Dictionary<int, byte[]>
        {
            [0] = [.. NativeFormatWriter.Unsigned(7), .. NativeFormatWriter.Unsigned(2)],
            [3] = [.. NativeFormatWriter.Unsigned(9), .. NativeFormatWriter.Unsigned(300)],
        };
        var blob = NativeFormatWriter.Array(4, entries);
        fixed (byte* data = blob)
        {
            var reader = new NativeFormat(data, (uint)blob.Length);
            Assert.True(reader.TryGetInterfaceCellInfo(2, out var itf, out var slot));
            Assert.Equal((7u, 2u), (itf, slot));
            Assert.True(reader.TryGetInterfaceCellInfo(4, out itf, out slot));
            Assert.Equal((9u, 300u), (itf, slot));
        }
    }

    [Fact]
    public void ACorruptArrayGivesNoElementRatherThanAReadOutsideIt()
    {
        var entries = Enumerable.Range(0, 16).ToDictionary(i => i, i => NativeFormatWriter.Unsigned((uint)i));
        var blob = NativeFormatWriter.Array(16, entries);
        for (var cut = 0; cut < blob.Length; cut++)
        {
            fixed (byte* data = blob)
            {
                var reader = new NativeFormat(data, (uint)cut);
                for (uint i = 0; i < 16; i++)
                {
                    if (reader.TryGetArrayElement(0, i, out var element))
                        Assert.True(element < (uint)cut);
                }
            }
        }
    }
}
