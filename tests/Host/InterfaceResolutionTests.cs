using DotKernel.Core.Rt;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class InterfaceResolutionTests : IDisposable
{
    private const nint AreaCode = 0x1000;
    private const nint DescribeCode = 0x2000;
    private const nint OverrideCode = 0x3000;

    private readonly TypeArena _types = new();
    private readonly MethodTable* _object;
    private readonly MethodTable* _measure;

    // Sealed slots are relative pointers, so their targets must lie near the types.
    private readonly nint DefaultCode;
    private readonly nint SealedCode;

    public InterfaceResolutionTests()
    {
        _object = _types.Define(ElementType.Class);
        _measure = _types.Define(ElementType.Interface);
        DefaultCode = _types.Code();
        SealedCode = _types.Code();
    }

    [Fact]
    public void FindsTheSlotTheTypesOwnMapNames()
    {
        var type = _types.Define(ElementType.Class, _object, vtable: [AreaCode, DescribeCode], interfaces: [_measure],
            standardEntries: [TypeArena.Entry(0, 0, 1), TypeArena.Entry(0, 1, 0)]);
        Assert.Equal(InterfaceResolutionResult.Found, InterfaceResolution.Resolve(type, _measure, 0, out var target));
        Assert.Equal(DescribeCode, target);
        Assert.Equal(InterfaceResolutionResult.Found, InterfaceResolution.Resolve(type, _measure, 1, out target));
        Assert.Equal(AreaCode, target);
    }

    [Fact]
    public void FindsAnImplementationInABaseClassThroughTheDerivedVTable()
    {
        var baseType = _types.Define(ElementType.Class, _object, vtable: [AreaCode], interfaces: [_measure],
            standardEntries: [TypeArena.Entry(0, 0, 0)]);
        var derived = _types.Define(ElementType.Class, baseType, vtable: [OverrideCode], interfaces: [_measure]);
        Assert.Equal(InterfaceResolutionResult.Found, InterfaceResolution.Resolve(derived, _measure, 0, out var target));
        Assert.Equal(OverrideCode, target);
    }

    [Fact]
    public void PrefersAStandardEntryInABaseClassToADefaultImplementation()
    {
        var baseType = _types.Define(ElementType.Class, _object, vtable: [AreaCode], interfaces: [_measure],
            standardEntries: [TypeArena.Entry(0, 0, 0)]);
        var derived = _types.Define(ElementType.Class, baseType, vtable: [AreaCode], interfaces: [_measure],
            standardEntries: [], defaultEntries: [TypeArena.Entry(0, 0, 1)], sealedSlots: [DefaultCode]);
        Assert.Equal(InterfaceResolutionResult.Found, InterfaceResolution.Resolve(derived, _measure, 0, out var target));
        Assert.Equal(AreaCode, target);
    }

    [Fact]
    public void UsesADefaultImplementationFromTheSealedVTable()
    {
        var type = _types.Define(ElementType.Class, _object, vtable: [AreaCode], interfaces: [_measure],
            standardEntries: [TypeArena.Entry(0, 0, 0)], defaultEntries: [TypeArena.Entry(0, 1, 1)], sealedSlots: [DefaultCode]);
        Assert.Equal(InterfaceResolutionResult.Found, InterfaceResolution.Resolve(type, _measure, 1, out var target));
        Assert.Equal(DefaultCode, target);
    }

    [Fact]
    public void ReadsASealedSlotAboveTheVTable()
    {
        var type = _types.Define(ElementType.Class, _object, vtable: [AreaCode], interfaces: [_measure],
            standardEntries: [TypeArena.Entry(0, 0, 2)], sealedSlots: [DefaultCode, SealedCode]);
        Assert.Equal(InterfaceResolutionResult.Found, InterfaceResolution.Resolve(type, _measure, 0, out var target));
        Assert.Equal(SealedCode, target);
    }

    [Fact]
    public void MatchesTheInterfaceAsWellAsTheSlot()
    {
        var other = _types.Define(ElementType.Interface);
        var type = _types.Define(ElementType.Class, _object, vtable: [AreaCode, DescribeCode], interfaces: [other, _measure],
            standardEntries: [TypeArena.Entry(0, 0, 0), TypeArena.Entry(1, 0, 1)]);
        Assert.Equal(InterfaceResolutionResult.Found, InterfaceResolution.Resolve(type, _measure, 0, out var target));
        Assert.Equal(DescribeCode, target);
    }

    [Fact]
    public void ReportsADiamondOrReabstraction()
    {
        var diamond = _types.Define(ElementType.Class, _object, interfaces: [_measure], standardEntries: [TypeArena.Entry(0, 0, 0xFFFE)]);
        Assert.Equal(InterfaceResolutionResult.NoSingleImplementation, InterfaceResolution.Resolve(diamond, _measure, 0, out _));
        var reabstracted = _types.Define(ElementType.Class, _object, interfaces: [_measure], standardEntries: [TypeArena.Entry(0, 0, 0xFFFF)]);
        Assert.Equal(InterfaceResolutionResult.NoSingleImplementation, InterfaceResolution.Resolve(reabstracted, _measure, 0, out _));
    }

    [Fact]
    public void ReportsAMissingImplementationAndAVariantInterface()
    {
        var plain = _types.Define(ElementType.Class, _object);
        Assert.Equal(InterfaceResolutionResult.NotImplemented, InterfaceResolution.Resolve(plain, _measure, 0, out _));
        var variant = _types.Define(ElementType.Interface, variance: true);
        Assert.Equal(InterfaceResolutionResult.NeedsVariance, InterfaceResolution.Resolve(plain, variant, 0, out _));
        Assert.Equal(InterfaceResolutionResult.NotImplemented, InterfaceResolution.Resolve(plain, plain, 0, out _));
    }

    [Fact]
    public void IgnoresAnEntryWhoseInterfaceIndexIsOutOfRange()
    {
        var type = _types.Define(ElementType.Class, _object, vtable: [AreaCode], interfaces: [_measure],
            standardEntries: [TypeArena.Entry(5, 0, 0)]);
        Assert.Equal(InterfaceResolutionResult.NotImplemented, InterfaceResolution.Resolve(type, _measure, 0, out _));
    }

    [Fact]
    public void FindsAnArraysInterfacesInItsOwnMapAndStopsThere()
    {
        // A T[] takes IList<T> and the rest from the corlib's Array<T> (#47), in the array type's own dispatch map; its
        // related type is the element type, which must never be searched as a base.
        var element = _types.Define(ElementType.Class, _object, vtable: [AreaCode], interfaces: [_measure],
            standardEntries: [TypeArena.Entry(0, 0, 0)]);
        var array = _types.Define(ElementType.SzArray, element, vtable: [DescribeCode], interfaces: [_measure],
            standardEntries: [TypeArena.Entry(0, 0, 0)]);
        Assert.Equal(InterfaceResolutionResult.Found, InterfaceResolution.Resolve(array, _measure, 0, out var target));
        Assert.Equal(DescribeCode, target);

        var bare = _types.Define(ElementType.SzArray, element);
        Assert.Equal(InterfaceResolutionResult.NeedsVariance, InterfaceResolution.Resolve(bare, _measure, 0, out _));
    }

    public void Dispose() => _types.Dispose();
}
