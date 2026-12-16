using DotKernel.Core.Rt;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class MethodTableTests
{
    [Fact]
    public void AnObjectNeedsItsBaseSize()
    {
        var type = new MethodTable { Flags = 0x0100_0000, BaseSize = 24 };
        Assert.False(type.HasComponentSize);
        Assert.Equal(0, type.ComponentSize);
        Assert.True(MethodTable.TryGetAllocationSize(&type, 0, out var bytes));
        Assert.Equal(24UL, bytes);
    }

    [Theory]
    [InlineData(1, 0L, 24UL)]           // byte[0]: base size only
    [InlineData(1, 5L, 32UL)]           // 24 + 5, rounded up to 8
    [InlineData(8, 3L, 48UL)]           // long[3]
    [InlineData(2, 0x7FFF_FFFFL, 0x1_0000_0018UL)]   // 24 + 0xFFFF_FFFE, rounded up to 8
    public void AnArrayNeedsItsBaseSizePlusItsElements(ushort componentSize, long length, ulong expected)
    {
        var type = new MethodTable { Flags = MethodTable.HasComponentSizeFlag | componentSize, BaseSize = 24 };
        Assert.True(type.HasComponentSize);
        Assert.Equal(componentSize, type.ComponentSize);
        Assert.True(MethodTable.TryGetAllocationSize(&type, length, out var bytes));
        Assert.Equal(expected, bytes);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(0x8000_0000L)]
    public void RefusesANegativeOrOversizedLength(long length)
    {
        var type = new MethodTable { Flags = MethodTable.HasComponentSizeFlag | 1, BaseSize = 24 };
        Assert.False(MethodTable.TryGetAllocationSize(&type, length, out _));
    }
}
