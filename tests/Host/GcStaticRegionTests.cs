using DotKernel.Core.Rt;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class GcStaticRegionTests
{
    private static TypeArena? s_types;

    // An object in the type arena: header, then the MethodTable pointer.
    private static byte* Allocate(MethodTable* type)
    {
        var block = s_types!.Take((int)type->BaseSize);
        var instance = block + 8;
        *(MethodTable**)instance = type;
        return instance;
    }

    private static byte* Fail(MethodTable* type) => null;

    [Fact]
    public void AllocatesUninitialisedBlocksAndCopiesPreinitialisedData()
    {
        using var types = new TypeArena();
        s_types = types;
        var statics = types.Define(ElementType.Class, baseSize: 32);   // two 8-byte fields

        var region = types.Take(12);
        var cells = types.Take(32);
        var data = types.Take(16);
        *(ulong*)data = 0x1111;
        *(ulong*)(data + 8) = 0x2222;

        // Cell 0: uninitialised. Cell 1: uninitialised with preinitialised data. Cell 2: already done.
        var plain = cells;
        var preinit = cells + 8;
        var done = cells + 16;
        *(int*)plain = (int)((byte*)statics + 1 - plain);
        *(int*)preinit = (int)((byte*)statics + 3 - preinit);
        TypeArena.WriteRelative(preinit + 4, data);
        *(int*)done = (int)((byte*)statics - done);
        TypeArena.WriteRelative(region, plain);
        TypeArena.WriteRelative(region + 4, preinit);
        TypeArena.WriteRelative(region + 8, done);

        Assert.Equal(2, GcStaticRegion.Initialise(region, 12, &Allocate));

        var first = *(byte**)plain;
        Assert.True(*(MethodTable**)first == statics);
        Assert.Equal(0UL, *(ulong*)(first + 8));

        var second = *(byte**)preinit;
        Assert.True(*(MethodTable**)second == statics);
        Assert.Equal(0x1111UL, *(ulong*)(second + 8));
        Assert.Equal(0x2222UL, *(ulong*)(second + 16));
    }

    [Fact]
    public void ReportsAFailedAllocation()
    {
        using var types = new TypeArena();
        var statics = types.Define(ElementType.Class, baseSize: 24);
        var region = types.Take(4);
        var cell = types.Take(8);
        *(int*)cell = (int)((byte*)statics + 1 - cell);
        TypeArena.WriteRelative(region, cell);
        Assert.Equal(-1, GcStaticRegion.Initialise(region, 4, &Fail));
    }
}
