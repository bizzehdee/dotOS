using DotKernel.Core.Rt;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class CastingTests : IDisposable
{
    private readonly TypeArena _types = new();
    private readonly MethodTable* _object;
    private readonly MethodTable* _valueType;
    private readonly MethodTable* _array;
    private readonly MethodTable* _shapeInterface;
    private readonly MethodTable* _otherInterface;
    private readonly MethodTable* _shape;
    private readonly MethodTable* _square;
    private readonly MethodTable* _rectangle;
    private readonly MethodTable* _int32;
    private readonly MethodTable* _uint32;
    private readonly MethodTable* _int64;
    private readonly MethodTable* _boolean;
    private readonly MethodTable* _byte;
    private readonly MethodTable* _point;

    public CastingTests()
    {
        _object = _types.Define(ElementType.Class);
        _valueType = _types.Define(ElementType.Class, _object);
        _array = _types.Define(ElementType.SystemArray, _object);
        _shapeInterface = _types.Define(ElementType.Interface);
        _otherInterface = _types.Define(ElementType.Interface);
        _shape = _types.Define(ElementType.Class, _object, interfaces: [_shapeInterface]);
        _square = _types.Define(ElementType.Class, _shape, interfaces: [_shapeInterface]);
        _rectangle = _types.Define(ElementType.Class, _shape, interfaces: [_shapeInterface]);
        _int32 = _types.Define(ElementType.Int32, _valueType);
        _uint32 = _types.Define(ElementType.UInt32, _valueType);
        _int64 = _types.Define(ElementType.Int64, _valueType);
        _boolean = _types.Define(ElementType.Boolean, _valueType);
        _byte = _types.Define(ElementType.Byte, _valueType);
        _point = _types.Define(ElementType.ValueType, _valueType, interfaces: [_otherInterface]);
    }

    [Fact]
    public void AClassIsItselfItsBasesAndObject()
    {
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(_square, _square, boxedSource: true));
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(_square, _shape, boxedSource: true));
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(_square, _object, boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(_square, _rectangle, boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(_shape, _square, boxedSource: true));
    }

    [Fact]
    public void AClassIsAnInterfaceItsInterfaceMapLists()
    {
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(_square, _shapeInterface, boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(_square, _otherInterface, boxedSource: true));
    }

    [Fact]
    public void AnInterfaceIsOnlyObject()
    {
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(_shapeInterface, _object, boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(_shapeInterface, _shape, boxedSource: true));
    }

    [Fact]
    public void OnlyABoxedValueTypeIsAnInterface()
    {
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(_point, _otherInterface, boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(_point, _otherInterface, boxedSource: false));
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(_point, _object, boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(_point, _object, boxedSource: false));
    }

    [Fact]
    public void ArraysOfReferencesAreCovariant()
    {
        var squares = _types.Array(_square);
        var shapes = _types.Array(_shape);
        var rectangles = _types.Array(_rectangle);
        var objects = _types.Array(_object);
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(squares, shapes, boxedSource: true));
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(squares, objects, boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(squares, rectangles, boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(shapes, squares, boxedSource: true));
    }

    [Fact]
    public void AnArrayIsSystemArrayAndObjectButNotAClass()
    {
        var squares = _types.Array(_square);
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(squares, _array, boxedSource: true));
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(squares, _object, boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(squares, _shape, boxedSource: true));
    }

    [Fact]
    public void ArraysOfPrimitivesMatchOnlyTheSameSizeAndKind()
    {
        var ints = _types.Array(_int32, componentSize: 4);
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(ints, _types.Array(_uint32, componentSize: 4), boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(ints, _types.Array(_int64), boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(_types.Array(_boolean, 1), _types.Array(_byte, 1), boxedSource: true));
        Assert.Equal(CastResult.No, Casting.AreAssignable(ints, _types.Array(_object), boxedSource: true));
    }

    [Fact]
    public void ArraysOfDifferentShapesDoNotMatch()
    {
        var single = _types.Array(_square);
        var multi = _types.Array(_square, baseSize: 32);
        Assert.Equal(CastResult.No, Casting.AreAssignable(single, multi, boxedSource: true));
    }

    [Fact]
    public void AVariantInterfaceNotListedNeedsVariance()
    {
        var variant = _types.Define(ElementType.Interface, variance: true);
        Assert.Equal(CastResult.NeedsVariance, Casting.AreAssignable(_square, variant, boxedSource: true));

        var listing = _types.Define(ElementType.Class, _object, interfaces: [variant]);
        Assert.Equal(CastResult.Yes, Casting.AreAssignable(listing, variant, boxedSource: true));
    }

    [Fact]
    public void UnboxingAllowsTheTypeAndEnumsWithTheirUnderlyingType()
    {
        var colour = _types.Define(ElementType.Int32, _valueType);
        Assert.True(Casting.CanUnbox(_int32, _int32));
        Assert.True(Casting.CanUnbox(colour, _int32));
        Assert.True(Casting.CanUnbox(_int32, colour));
        Assert.False(Casting.CanUnbox(_int32, _uint32));
        Assert.False(Casting.CanUnbox(_int32, _int64));
        Assert.False(Casting.CanUnbox(_point, _types.Define(ElementType.ValueType, _valueType)));

        var flag = _types.Define(ElementType.Boolean, _valueType);
        Assert.False(Casting.CanUnbox(flag, _boolean));
    }

    public void Dispose() => _types.Dispose();
}
