using DotKernel.Core.Rt;
using DotKernel.Tests.Host.Infrastructure;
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

    [Fact]
    public void DecodesTheKindAndFlags()
    {
        using var types = new TypeArena();
        var obj = types.Define(ElementType.Class);
        var itf = types.Define(ElementType.Interface, variance: true);
        var value = types.Define(ElementType.Int32, obj);
        var array = types.Array(obj);

        Assert.Equal(ElementType.Class, obj->ElementType);
        Assert.False(obj->IsValueType);
        Assert.True(itf->IsInterface);
        Assert.True(itf->HasGenericVariance);
        Assert.True(value->IsValueType);
        Assert.True(value->IsPrimitive);
        Assert.True(array->IsArray);
        Assert.True(array->IsParameterized);
        Assert.True(array->RelatedParameterType == obj);
        Assert.True(array->BaseType == null);
        Assert.True(value->BaseType == obj);
    }

    [Fact]
    public void FindsTheVTableAndInterfaceMapAfterTheHeader()
    {
        using var types = new TypeArena();
        var first = types.Define(ElementType.Interface);
        var second = types.Define(ElementType.Interface);
        var type = types.Define(ElementType.Class, vtable: [0x10, 0x20, 0x30], interfaces: [first, second]);

        Assert.Equal((nint)0x20, MethodTable.VTable(type)[1]);
        Assert.True(MethodTable.InterfaceMap(type)[1] == second);
        Assert.Equal((nuint)type + 24 + 3 * 8, (nuint)MethodTable.InterfaceMap(type));
    }

    [Fact]
    public void FollowsRelativePointersToTheDispatchMapAndSealedVTable()
    {
        using var types = new TypeArena();
        var itf = types.Define(ElementType.Interface);
        var first = types.Code();
        var second = types.Code();
        var type = types.Define(ElementType.Class, vtable: [0x10], interfaces: [itf],
            standardEntries: [TypeArena.Entry(0, 3, 4)], defaultEntries: [TypeArena.Entry(0, 5, 6)], sealedSlots: [first, second]);

        var map = MethodTable.DispatchMap(type);
        Assert.True(map != null);
        Assert.Equal(1, map->StandardEntryCount);
        Assert.Equal(1, map->DefaultEntryCount);
        Assert.Equal(6, DispatchMap.Entries(map)[1].ImplementationSlot);
        Assert.Equal(second, MethodTable.SealedVirtualSlot(type, 1));
    }

    [Fact]
    public void ATypeWithoutOptionalTablesHasNone()
    {
        using var types = new TypeArena();
        var type = types.Define(ElementType.Class);
        Assert.True(MethodTable.DispatchMap(type) == null);
        Assert.Equal((nint)0, MethodTable.SealedVirtualSlot(type, 0));
        Assert.True(MethodTable.NullableType(type) == null);
    }

    [Fact]
    public void FindsTheSealedVTableAfterTheDispatchMapPointer()
    {
        using var types = new TypeArena();
        var code = types.Code();
        var withoutMap = types.Define(ElementType.Class, sealedSlots: [code]);
        Assert.Equal(code, MethodTable.SealedVirtualSlot(withoutMap, 0));
    }

    [Fact]
    public void ReadsANullablesValueTypeAndValueOffset()
    {
        using var types = new TypeArena();
        var int64 = types.Define(ElementType.Int64);
        // NullableValueOffset is log2 in bits 8-10 of the extra flags: 3 means 8 bytes.
        var nullable = types.Define(ElementType.Nullable, genericArgument: int64, flagsEx: 3 << 8);
        Assert.True(nullable->IsNullable);
        Assert.True(MethodTable.NullableType(nullable) == int64);
        Assert.Equal(8u, nullable->NullableValueOffset);
    }

    [Fact]
    public void AValueTypesSizeExcludesHeaderPointerAndPadding()
    {
        // A 6-byte struct boxed: 8 header + 8 MethodTable + 6, padded to 24 (padding 2 in bits 5-7).
        var type = new MethodTable { Flags = ((uint)ElementType.ValueType << 26) | (2 << 5), BaseSize = 24 };
        Assert.Equal(6u, type.ValueTypeSize);
    }
}
