using DotKernel.Core.Rt;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class ReadyToRunHeaderTests
{
    private static NativeBuffer Header(ushort major, byte rowSize, params (int Id, int Length, ulong Start)[] rows)
    {
        var buffer = new NativeBuffer(16 + 16 * rows.Length);
        var p = buffer.Pointer;
        *(uint*)p = ReadyToRunHeader.Signature;
        *(ushort*)(p + 4) = major;
        *(ushort*)(p + 12) = (ushort)rows.Length;
        p[14] = rowSize;
        for (var i = 0; i < rows.Length; i++)
        {
            var row = p + 16 + 16 * i;
            *(int*)row = rows[i].Id;
            *(int*)(row + 4) = rows[i].Length;
            *(ulong*)(row + 8) = rows[i].Start;
        }

        return buffer;
    }

    [Fact]
    public void FindsASectionByItsId()
    {
        using var header = Header(26, 16, (201, 8, 0x1000), (210, 32, 0x2000));
        Assert.True(ReadyToRunHeader.TryFindSection(header.Pointer, 210, out var start, out var length));
        Assert.Equal(0x2000UL, (ulong)start);
        Assert.Equal(32u, length);
        Assert.False(ReadyToRunHeader.TryFindSection(header.Pointer, 209, out _, out _));
    }

    [Fact]
    public void RefusesAnotherMajorVersionOrRowSize()
    {
        using var future = Header(27, 16, (210, 32, 0x2000));
        Assert.False(ReadyToRunHeader.IsSupported(future.Pointer));
        Assert.False(ReadyToRunHeader.TryFindSection(future.Pointer, 210, out _, out _));

        using var wide = Header(26, 24, (210, 32, 0x2000));
        Assert.False(ReadyToRunHeader.IsSupported(wide.Pointer));
    }

    [Fact]
    public void RefusesANegativeLengthOrNullStart()
    {
        using var header = Header(26, 16, (210, -4, 0x2000), (209, 8, 0));
        Assert.False(ReadyToRunHeader.TryFindSection(header.Pointer, 210, out _, out _));
        Assert.False(ReadyToRunHeader.TryFindSection(header.Pointer, 209, out _, out _));
    }

    [Fact]
    public void FollowsANativeReferenceAndRefusesAnIndexPastTheTable()
    {
        using var table = new NativeBuffer(64);
        TypeArena.WriteRelative(table.Pointer + 4, table.Pointer + 40);
        Assert.Equal((ulong)table.Pointer + 40, (ulong)ReadyToRunHeader.NativeReference(table.Pointer, 8, 1));
        Assert.True(ReadyToRunHeader.NativeReference(table.Pointer, 8, 2) == null);
    }
}
