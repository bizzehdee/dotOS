using DotKernel.AcpiSubsystem.Aml;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;
using static DotKernel.Tests.Host.Infrastructure.Asl;

namespace DotKernel.Tests.Host;

/// <summary>The AML interpreter (#62): opcodes, conversions, stores, fields and the namespace, on code assembled here.</summary>
public sealed class AmlTests
{
    private readonly AmlTestHost _host = new();

    // ---- Integers and logic -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AmlOp.Add, 5, 3, 8)]
    [InlineData(AmlOp.Subtract, 3, 5, ulong.MaxValue - 1)]
    [InlineData(AmlOp.Multiply, 0x1_0000_0001, 3, 0x3_0000_0003)]
    [InlineData(AmlOp.ShiftLeft, 1, 63, 1UL << 63)]
    [InlineData(AmlOp.ShiftLeft, 1, 64, 0)]
    [InlineData(AmlOp.ShiftRight, 0x100, 4, 0x10)]
    [InlineData(AmlOp.ShiftRight, 0x100, 200, 0)]
    [InlineData(AmlOp.And, 0xF0, 0x3C, 0x30)]
    [InlineData(AmlOp.Nand, 0xF0, 0x3C, ~0x30UL)]
    [InlineData(AmlOp.Or, 0xF0, 0x0F, 0xFF)]
    [InlineData(AmlOp.Nor, 0xF0, 0x0F, ~0xFFUL)]
    [InlineData(AmlOp.Xor, 0xF0, 0x3C, 0xCC)]
    [InlineData(AmlOp.Mod, 17, 5, 2)]
    public void ArithmeticGivesItsResultAndStoresIt(int opcode, ulong a, ulong b, ulong expected)
    {
        Assert.Equal(expected, Integer(Return(Op(opcode, Int(a), Int(b), None))));
        Assert.Equal(expected, Integer(Op(opcode, Int(a), Int(b), Local(0)), Return(Local(0))));
    }

    [Theory]
    [InlineData(AmlOp.Not, 0, ulong.MaxValue)]
    [InlineData(AmlOp.FindSetLeftBit, 0x90, 8)]
    [InlineData(AmlOp.FindSetLeftBit, 0, 0)]
    [InlineData(AmlOp.FindSetRightBit, 0x90, 5)]
    [InlineData(AmlOp.FindSetRightBit, 0, 0)]
    [InlineData(AmlOp.FromBcd, 0x1234, 1234)]
    [InlineData(AmlOp.ToBcd, 1234, 0x1234)]
    public void UnaryOperators(int opcode, ulong value, ulong expected) =>
        Assert.Equal(expected, Integer(Return(Op(opcode, Int(value), None))));

    [Fact]
    public void DivideStoresTheRemainderAndTheQuotient()
    {
        Assert.Equal(0x0302UL, Integer(
            Op(AmlOp.Divide, Int(17), Int(5), Local(0), Local(1)),
            Return(Op(AmlOp.Or, Op(AmlOp.ShiftLeft, Local(1), Int(8), None), Local(0), None))));
        Assert.Equal(AmlError.DivideByZero, Error(Op(AmlOp.Divide, Int(17), Zero, None, None)));
        Assert.Equal(AmlError.DivideByZero, Error(Op(AmlOp.Mod, Int(17), Zero, None)));
    }

    [Fact]
    public void IntegersHave32BitsWhenTheDsdtIsOfRevision1()
    {
        var result = Run(1, [], Return(Op(AmlOp.Add, Ones, Int(2), None)));
        Assert.Equal(1UL, ((AmlInteger)result.Value!).Value);
        Assert.Equal(0xFFFFFFFFUL, ((AmlInteger)Run(1, [], Return(Ones)).Value!).Value);
        Assert.Equal(4UL, ((AmlInteger)Run(1, [], Store(One, Local(0)), Return(Op(AmlOp.SizeOf, Local(0)))).Value!).Value);
        Assert.Equal("00000012", Run(1, [], Return(Op(AmlOp.Concatenate, Str(""), Int(0x12), None))).Value!.ToString());
        Assert.Equal(0UL, ((AmlInteger)Run(1, [], Return(Op(AmlOp.ShiftLeft, One, Int(32), None))).Value!).Value);
    }

    [Theory]
    [InlineData(AmlOp.LogicalEqual, "a", "a", true)]
    [InlineData(AmlOp.LogicalEqual, "a", "ab", false)]
    [InlineData(AmlOp.LogicalLess, "a", "ab", true)]
    [InlineData(AmlOp.LogicalGreater, "b", "ab", true)]
    [InlineData(AmlOp.LogicalLess, "b", "ab", false)]
    public void StringsCompareByteByByteThenByLength(int opcode, string a, string b, bool expected) =>
        Assert.Equal(expected ? ulong.MaxValue : 0, Integer(Return(Op(opcode, Str(a), Str(b)))));

    [Fact]
    public void LogicTakesTheFirstOperandsType()
    {
        Assert.Equal(ulong.MaxValue, Integer(Return(Op(AmlOp.LogicalEqual, Int(0x1F), Str("1F")))));
        Assert.Equal(ulong.MaxValue, Integer(Return(Op(AmlOp.LogicalEqual, Str("000000000000001F"), Int(0x1F)))));
        Assert.Equal(ulong.MaxValue, Integer(Return(Op(AmlOp.LogicalEqual, Int(0x0201), Bytes(1, 2)))));
        Assert.Equal(ulong.MaxValue, Integer(Return(Op(AmlOp.LogicalAnd, One, Int(2)))));
        Assert.Equal(0UL, Integer(Return(Op(AmlOp.LogicalOr, Zero, Zero))));
        Assert.Equal(ulong.MaxValue, Integer(Return(Op(AmlOp.LogicalNot, Zero))));
    }

    [Fact]
    public void IncrementAndDecrementChangeTheirTarget()
    {
        Assert.Equal(6UL, Integer(Store(Int(5), Local(0)), Op(AmlOp.Increment, Local(0)), Return(Local(0))));
        Assert.Equal(4UL, Integer(Store(Int(5), Local(0)), Op(AmlOp.Decrement, Local(0)), Return(Local(0))));
    }

    // ---- Conversions --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("12", 12)]
    [InlineData("0x12", 0x12)]
    [InlineData("  12xyz", 12)]
    [InlineData("zz", 0)]
    [InlineData("", 0)]
    public void ToIntegerReadsDecimalUnlessThereIsAPrefix(string text, ulong expected) =>
        Assert.Equal(expected, Integer(Return(Op(AmlOp.ToInteger, Str(text), None))));

    [Fact]
    public void AStringBecomesAnIntegerAsHexadecimal()
    {
        Assert.Equal(0x12UL, Integer(Return(Op(AmlOp.Add, Str("12"), Zero, None))));
        Assert.Equal(0x1234567890ABCDEFUL, Integer(Return(Op(AmlOp.Add, Str("1234567890ABCDEF99"), Zero, None))));
    }

    [Fact]
    public void ABufferBecomesAnIntegerFromItsFirstBytes()
    {
        Assert.Equal(0x030201UL, Integer(Return(Op(AmlOp.ToInteger, Bytes(1, 2, 3), None))));
        Assert.Equal(0x0807060504030201UL, Integer(Return(Op(AmlOp.ToInteger, Bytes(1, 2, 3, 4, 5, 6, 7, 8, 9), None))));
        Assert.Equal(AmlError.OperandType, Error(Return(Op(AmlOp.ToInteger, Bytes(), None))));
    }

    [Fact]
    public void ExplicitStringConversions()
    {
        Assert.Equal("0x000000000000001F", Text(Return(Op(AmlOp.ToHexString, Int(0x1F), None))));
        Assert.Equal("31", Text(Return(Op(AmlOp.ToDecimalString, Int(0x1F), None))));
        Assert.Equal("0x01,0xFF", Text(Return(Op(AmlOp.ToHexString, Bytes(1, 255), None))));
        Assert.Equal("1,255", Text(Return(Op(AmlOp.ToDecimalString, Bytes(1, 255), None))));
        Assert.Equal("AB", Text(Return(Op(AmlOp.ToStringOp, Bytes(65, 66, 0, 67), Ones, None))));
        Assert.Equal("A", Text(Return(Op(AmlOp.ToStringOp, Bytes(65, 66, 0, 67), One, None))));
        Assert.Equal([65, 66, 0], Buffer(Return(Op(AmlOp.ToBuffer, Str("AB"), None))));
        Assert.Equal([0x1F, 0, 0, 0, 0, 0, 0, 0], Buffer(Return(Op(AmlOp.ToBuffer, Int(0x1F), None))));
    }

    [Fact]
    public void ConcatenateTakesTheFirstOperandsType()
    {
        Assert.Equal([1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0], Buffer(Return(Op(AmlOp.Concatenate, One, Int(2), None))));
        Assert.Equal("a0x01 0x02", Text(Return(Op(AmlOp.Concatenate, Str("a"), Bytes(1, 2), None))));
        Assert.Equal("ab", Text(Return(Op(AmlOp.Concatenate, Str("a"), Str("b"), None))));
        Assert.Equal([1, (byte)'a', 0], Buffer(Return(Op(AmlOp.Concatenate, Bytes(1), Str("a"), None))));
        Assert.Equal("a[Device Object]", Text([Device("DEV0")], Return(Op(AmlOp.Concatenate, Str("a"), N("DEV0"), None))));
    }

    [Fact]
    public void ConcatenateResTemplateKeepsOneEndTag()
    {
        Assert.Equal([0x22, 1, 0, 0x22, 2, 0, 0x79, 0], Buffer(Return(
            Op(AmlOp.ConcatenateTemplate, Bytes(0x22, 1, 0, 0x79, 0), Bytes(0x22, 2, 0, 0x79, 0), None))));
        Assert.Equal([0x79, 0], Buffer(Return(Op(AmlOp.ConcatenateTemplate, Bytes(), Bytes(), None))));
        foreach (byte[] bad in new byte[][] { [0x22, 1], [0x79], [0x22, 1, 0, 0x79], [0, 0, 0, 0x79, 0] })
            Assert.Equal(AmlError.NoEndTag, Error(Return(Op(AmlOp.ConcatenateTemplate, Bytes(bad), Bytes(), None))));
    }

    [Theory]
    [InlineData(1, 3, "ell")]
    [InlineData(3, 100, "lo")]
    [InlineData(9, 1, "")]
    [InlineData(1, ulong.MaxValue, "ello")]
    public void MidStaysInsideItsSource(ulong index, ulong length, string expected) =>
        Assert.Equal(expected, Text(Return(Op(AmlOp.Mid, Str("hello"), Int(index), Int(length), None))));

    // ---- Stores -------------------------------------------------------------------------------------------------------

    [Fact]
    public void AStoreToANameConvertsToTheNamesType()
    {
        Assert.Equal(0x1FUL, Integer([Named("OBJ0", Zero)], Store(Str("1F"), N("OBJ0")), Return(N("OBJ0"))));
        Assert.Equal("000000000000001F", Text([Named("OBJ0", Str("x"))], Store(Int(0x1F), N("OBJ0")), Return(N("OBJ0"))));
        // A buffer keeps its length.
        Assert.Equal([9, 0, 0], Buffer([Named("OBJ0", Bytes(1, 2, 3))], Store(Bytes(9), N("OBJ0")), Return(N("OBJ0"))));
        Assert.Equal([9, 8], Buffer([Named("OBJ0", Bytes(1, 2))], Store(Bytes(9, 8, 7), N("OBJ0")), Return(N("OBJ0"))));
        Assert.Equal(AmlError.OperandType, Error([Named("OBJ0", Zero)], Store(Package(One), N("OBJ0"))));
        Assert.Equal(AmlError.TargetType, Error([Device("DEV0")], Store(One, N("DEV0"))));
    }

    [Fact]
    public void CopyObjectReplacesTheObject() =>
        Assert.Equal("a", Text([Named("OBJ0", Zero)], Op(AmlOp.CopyObject, Str("a"), N("OBJ0")), Return(N("OBJ0"))));

    [Fact]
    public void AStoreCopies()
    {
        Assert.Equal([1, 2], Buffer(
            [Named("OBJ0", Bytes(1, 2))],
            Store(N("OBJ0"), Local(0)),
            Store(Int(9), Op(AmlOp.Index, Local(0), Zero, None)),
            Return(N("OBJ0"))));
    }

    [Fact]
    public void AStoreGoesThroughAReferenceInAnArgumentButNotInALocal()
    {
        byte[][] declared = [Named("OBJ0", Zero), Method("SETA", 1, Store(Int(7), Arg(0)))];
        Assert.Equal(7UL, Integer(declared, N("SETA"), Op(AmlOp.RefOf, N("OBJ0")), Return(N("OBJ0"))));
        Assert.Equal(7UL, Integer(declared, Store(One, Local(3)), N("SETA"), Op(AmlOp.RefOf, Local(3)), Return(Local(3))));
        Assert.Equal(0UL, Integer(declared, Store(Op(AmlOp.RefOf, N("OBJ0")), Local(0)), Store(Int(7), Local(0)), Return(N("OBJ0"))));
        Assert.Equal(7UL, Integer(
            declared, Store(Op(AmlOp.RefOf, N("OBJ0")), Local(0)), Store(Int(7), Op(AmlOp.DerefOf, Local(0))), Return(N("OBJ0"))));
        Assert.Equal(8UL, Integer(
            [Method("INCA", 1, Op(AmlOp.Increment, Arg(0)))],
            Store(Int(7), Local(3)), N("INCA"), Op(AmlOp.RefOf, Local(3)), Return(Local(3))));
    }

    [Fact]
    public void AReferenceToItselfIsFollowedOnce()
    {
        // As in ACPICA, the store goes one step on: back to the argument.
        Assert.Equal(1UL, Integer(
            [Method("LOOP", 1, Store(Op(AmlOp.RefOf, Arg(0)), Arg(0)), Store(One, Arg(0)), Return(Arg(0)))], Return(Join(N("LOOP"), Zero))));
        Assert.Equal(0UL, Integer(Store(Op(AmlOp.RefOf, Local(0)), Local(0)), Return(Op(AmlOp.ObjectType, Local(0)))));
    }

    [Fact]
    public void AReferenceToAnArgumentIsToTheArgumentItself()
    {
        byte[][] body = [Store(Op(AmlOp.RefOf, Arg(0)), Local(0)), Return(Op(AmlOp.DerefOf, Op(AmlOp.DerefOf, Local(0))))];
        Assert.Equal(5UL, Integer([Named("OBJ0", Int(5)), Method("READ", 1, body)], Return(Join(N("READ"), Op(AmlOp.RefOf, N("OBJ0"))))));
        // RefOf(Arg0) as a target replaces what the argument holds; DerefOf(RefOf(Arg0)) is what that refers to.
        Assert.Equal(5UL, Integer(
            [Named("OBJ0", Int(5)), Method("SETA", 1, Store(Int(7), Op(AmlOp.RefOf, Arg(0))))],
            N("SETA"), Op(AmlOp.RefOf, N("OBJ0")), Return(N("OBJ0"))));
        Assert.Equal(7UL, Integer(
            [Named("OBJ0", Int(5)), Method("SETA", 1, Store(Op(AmlOp.RefOf, Arg(0)), Local(0)), Store(Int(7), Op(AmlOp.DerefOf, Local(0))))],
            N("SETA"), Op(AmlOp.RefOf, N("OBJ0")), Return(N("OBJ0"))));
    }

    [Fact]
    public void AnObjectGivenByItsNameIsNotAReferenceToIt()
    {
        byte[][] declared = [Device("DEV0"), Op(AmlOp.Event, N("EVT0")), Method("SETA", 1, Store(Int(7), Arg(0)), Return(Arg(0)))];
        foreach (var name in new[] { "DEV0", "EVT0" })
        {
            Assert.Equal(7UL, Integer(declared, Return(Join(N("SETA"), N(name)))));
            Assert.Equal(AmlError.TargetType, Error(declared, Return(Join(N("SETA"), Op(AmlOp.RefOf, N(name))))));
        }
    }

    [Fact]
    public void CopyObjectGivesARegionAnotherName()
    {
        _host.Memory[0x20] = 9;
        byte[][] declared =
        [
            Region("REG0", AmlSpace.SystemMemory, Int(0x20), Int(4)), Region("REG1", AmlSpace.SystemMemory, Zero, One), Named("PKG0", Package(N("REG0"))),
        ];
        foreach (var source in new[] { N("REG0"), Op(AmlOp.DerefOf, Op(AmlOp.Index, N("PKG0"), Zero, None)) })
        {
            Assert.Equal(9UL, Integer(
                declared, Op(AmlOp.CopyObject, source, N("REG1")), Field("REG1", 0x01, Entry("FLD0", 8)), Return(N("FLD0"))));
        }
    }

    [Theory]
    [InlineData(AmlOp.ToInteger)]
    [InlineData(AmlOp.FromBcd)]
    [InlineData(AmlOp.ToBcd)]
    public void AConvertingOperatorGivesItsTargetTheResultsType(int opcode) =>
        Assert.Equal(1UL, Integer([Named("OBJ0", Str("x"))], Op(opcode, Int(3), N("OBJ0")), Return(Op(AmlOp.ObjectType, N("OBJ0")))));

    [Fact]
    public void OtherOperatorsConvertToTheirTargetsType() =>
        Assert.Equal(2UL, Integer([Named("OBJ0", Str("1"))], Op(AmlOp.Increment, N("OBJ0")), Return(Op(AmlOp.ObjectType, N("OBJ0")))));

    // ---- Packages, references, SizeOf and ObjectType -------------------------------------------------------------------

    [Fact]
    public void IndexGivesAnElementThatCanBeReadAndStoredTo()
    {
        Assert.Equal(2UL, Integer(Return(Op(AmlOp.DerefOf, Op(AmlOp.Index, Package(One, Int(2)), One, None)))));
        Assert.Equal(5UL, Integer(
            [Named("PKG0", Package(One, Int(2)))],
            Store(Int(5), Op(AmlOp.Index, N("PKG0"), One, None)),
            Return(Op(AmlOp.DerefOf, Op(AmlOp.Index, N("PKG0"), One, None)))));
        Assert.Equal((ulong)'e', Integer(Return(Op(AmlOp.DerefOf, Op(AmlOp.Index, Str("hello"), One, None)))));
        Assert.Equal(AmlError.PackageLimit, Error(Op(AmlOp.Index, Package(One), One, None)));
        Assert.Equal(AmlError.BufferLimit, Error(Op(AmlOp.Index, Bytes(1), One, None)));
        Assert.Equal(AmlError.StringLimit, Error(Op(AmlOp.Index, Str(""), Zero, None)));
    }

    [Fact]
    public void APackageMayNameWhatComesLater()
    {
        byte[][] declared = [Named("PKG0", Package(N("LATE"), N("DEV0"), N("GONE"))), Named("LATE", Int(5)), Device("DEV0")];
        Assert.Equal(5UL, Integer(declared, Return(Op(AmlOp.DerefOf, Op(AmlOp.Index, N("PKG0"), Zero, None)))));
        var reference = Run(2, declared, Return(Op(AmlOp.DerefOf, Op(AmlOp.Index, N("PKG0"), One, None)))).Value;
        Assert.Equal(@"\DEV0", ((AmlNodeReference)reference!).Node.ToString());
        Assert.Equal(AmlError.NotFound, Error(declared, Return(Op(AmlOp.DerefOf, Op(AmlOp.Index, N("PKG0"), Int(2), None)))));
    }

    [Fact]
    public void APackageMayHaveFewerElementsThanItsCount()
    {
        var package = Block(AmlOp.Package, [3], One);
        Assert.Equal(3UL, Integer(Store(package, Local(0)), Return(Op(AmlOp.SizeOf, Local(0)))));
        Assert.Equal(AmlError.UninitializedElement, Error(Return(Op(AmlOp.DerefOf, Op(AmlOp.Index, package, One, None)))));
        Assert.Equal(4UL, Integer(Store(Block(AmlOp.VariablePackage, Op(AmlOp.Add, Int(3), One, None), One), Local(0)), Return(Op(AmlOp.SizeOf, Local(0)))));
    }

    [Fact]
    public void DerefOfTakesANameInAString()
    {
        Assert.Equal(5UL, Integer([Named("OBJ0", Int(5))], Return(Op(AmlOp.DerefOf, Str(@"\OBJ0")))));
        Assert.Equal(AmlError.NotFound, Error(Return(Op(AmlOp.DerefOf, Str("NONE")))));
        Assert.Equal(5UL, Integer([Named("OBJ0", Int(5))], Return(Op(AmlOp.DerefOf, Str("obj0")))));
        Assert.Equal(AmlError.BadName, Error(Return(Op(AmlOp.DerefOf, Str("no!")))));
        Assert.Equal(AmlError.OperandType, Error(Return(Op(AmlOp.DerefOf, One))));
    }

    [Fact]
    public void CondRefOfSaysWhetherANameExists()
    {
        Assert.Equal(0UL, Integer(Return(Op(AmlOp.CondRefOf, N("NONE"), Local(0)))));
        Assert.Equal(5UL, Integer(
            [Named("OBJ0", Int(5))], If(Op(AmlOp.CondRefOf, N("OBJ0"), Local(0)), Return(Op(AmlOp.DerefOf, Local(0)))), Return(Zero)));
    }

    [Fact]
    public void SizeOfAndObjectTypeLookThroughReferences()
    {
        Assert.Equal(3UL, Integer(Store(Bytes(1, 2, 3), Local(0)), Return(Op(AmlOp.SizeOf, Local(0)))));
        Assert.Equal(5UL, Integer(Store(Str("hello"), Local(0)), Return(Op(AmlOp.SizeOf, Local(0)))));
        Assert.Equal(AmlError.OperandType, Error([Device("DEV0")], Op(AmlOp.SizeOf, N("DEV0"))));
        byte[][] declared =
        [
            Named("INT0", One), Named("STR0", Str("")), Named("BUF0", Bytes(1)), Named("PKG0", Package()), Device("DEV0"),
            Op(AmlOp.Event, N("EVT0")), Method("MTH0", 0), Op(AmlOp.Mutex, N("MTX0"), [0]), Region("REG0", AmlSpace.SystemMemory, Zero, One),
            Field("REG0", 0, Entry("FLD0", 8)), Block(AmlOp.ThermalZone, N("THM0")), Op(AmlOp.CreateByteField, N("BUF0"), Zero, N("BFD0")),
            Block(AmlOp.PowerResource, N("PWR0"), [0, 0, 0]), Block(AmlOp.Processor, N("CPU0"), [1, 0, 0, 0, 0, 0]),
        ];
        (string, ulong)[] expected =
        [
            ("INT0", 1), ("STR0", 2), ("BUF0", 3), ("PKG0", 4), ("FLD0", 5), ("DEV0", 6), ("EVT0", 7), ("MTH0", 8), ("MTX0", 9),
            ("REG0", 10), ("PWR0", 11), ("CPU0", 12), ("THM0", 13), ("BFD0", 14),
        ];
        foreach (var (name, type) in expected)
            Assert.Equal(type, Integer(declared, Return(Op(AmlOp.ObjectType, N(name)))));
        Assert.Equal(16UL, Integer(Return(Op(AmlOp.ObjectType, Debug))));
        Assert.Equal(0UL, Integer(Return(Op(AmlOp.ObjectType, Local(0)))));
        Assert.Equal(AmlError.Uninitialized, Error(Op(AmlOp.SizeOf, Local(0))));
        // A byte of a string or buffer is a buffer field, also through a local.
        foreach (var source in new[] { Str("a"), Bytes(1) })
            Assert.Equal(14UL, Integer(Store(Op(AmlOp.Index, source, Zero, None), Local(0)), Return(Op(AmlOp.ObjectType, Local(0)))));
        // Read, a field is its value: through DerefOf, and in a package.
        Assert.Equal(1UL, Integer(declared, Return(Op(AmlOp.ObjectType, Op(AmlOp.DerefOf, Op(AmlOp.RefOf, N("FLD0")))))));
        Assert.Equal(1UL, Integer(declared, Return(Op(AmlOp.ObjectType, Op(AmlOp.Index, Package(N("FLD0")), Zero, None)))));
    }

    [Theory]
    [InlineData(1, 20, 0, 0, 1)]        // equal
    [InlineData(5, 15, 3, 30, 1)]       // above 15 and below 30
    [InlineData(4, 30, 0, 0, 2)]        // at least 30
    [InlineData(2, 10, 0, 0, 0)]        // at most 10
    [InlineData(1, 99, 0, 0, ulong.MaxValue)]
    public void MatchFindsTheFirstElementThatMeetsBothConditions(byte first, ulong a, byte second, ulong b, ulong expected) =>
        Assert.Equal(expected, Integer(Return(Op(
            AmlOp.Match, Package(Int(10), Int(20), Int(30)), [first], Int(a), [second], Int(b), Zero))));

    // ---- Control flow and methods --------------------------------------------------------------------------------------

    [Fact]
    public void IfAndElse()
    {
        Assert.Equal(1UL, Integer(If(One, Return(One)), Else(Return(Int(2))), Return(Int(3))));
        Assert.Equal(2UL, Integer(If(Zero, Return(One)), Else(Return(Int(2))), Return(Int(3))));
        Assert.Equal(3UL, Integer(If(Zero, Return(One)), Return(Int(3))));
        Assert.Equal(4UL, Integer(
            If(Zero, Return(One)), Else(If(Zero, Return(Int(2))), Else(Store(Int(4), Local(0)))), Return(Local(0))));
    }

    [Fact]
    public void WhileWithBreakAndContinue()
    {
        // The sum of the odd numbers below 10.
        Assert.Equal(25UL, Integer(
            Store(Zero, Local(0)),
            Store(Zero, Local(1)),
            While(
                One,
                Op(AmlOp.Increment, Local(0)),
                If(Op(AmlOp.LogicalGreater, Local(0), Int(9)), Op(AmlOp.Break)),
                If(Op(AmlOp.LogicalNot, Op(AmlOp.And, Local(0), One, None)), Op(AmlOp.Continue)),
                Op(AmlOp.Add, Local(1), Local(0), Local(1))),
            Return(Local(1))));
        Assert.Equal(5UL, Integer(While(One, While(One, Op(AmlOp.Break)), Return(Int(5))), Return(Zero)));
        Assert.Equal(AmlError.BadOpcode, Error(Op(AmlOp.Break)));
    }

    [Fact]
    public void ABreakDoesNotLeaveTheCallersLoop() =>
        Assert.Equal(AmlError.BadOpcode, Error([Method("BRKS", 0, Op(AmlOp.Break))], While(One, N("BRKS"))));

    [Fact]
    public void MethodsTakeArgumentsAndRecurse()
    {
        var factorial = Method(
            "FACT", 1,
            If(Op(AmlOp.LogicalLess, Arg(0), Int(2)), Return(One)),
            Return(Op(AmlOp.Multiply, Arg(0), N("FACT"), Op(AmlOp.Subtract, Arg(0), One, None), None)));
        Assert.Equal(3628800UL, Integer([factorial], Return(Join(N("FACT"), Int(10)))));
    }

    [Fact]
    public void WhatAMethodMakesGoesWhenItEnds()
    {
        byte[][] declared = [Method("MAKE", 0, Named("TMP0", Int(5)), Return(N("TMP0")))];
        Assert.Equal(10UL, Integer(declared, Return(Op(AmlOp.Add, N("MAKE"), N("MAKE"), None))));
        Assert.Equal(0UL, Integer(declared, N("MAKE"), Return(Op(AmlOp.CondRefOf, N(@"\MAKE.TMP0"), None))));
    }

    [Fact]
    public void AMethodWithoutAValueCannotBeAnOperand() =>
        Assert.Equal(AmlError.OperandType, Error([Method("NONE", 0)], Store(N("NONE"), Local(0))));

    // ---- Names --------------------------------------------------------------------------------------------------------

    [Fact]
    public void ANameIsLookedForInTheEnclosingScopes()
    {
        byte[][] declared =
        [
            Named("OBJ0", One),
            Device(@"\_SB.DEV0", Named("OBJ1", Int(2)), Device("DEV1", Method("GETS", 0, Return(Op(AmlOp.Add, N("OBJ0"), N("^^OBJ1"), None))))),
            Op(AmlOp.Alias, N(@"\_SB.DEV0.OBJ1"), N("ALS0")),
        ];
        Assert.Equal(3UL, Integer(declared, Return(N(@"\_SB.DEV0.DEV1.GETS"))));
        Assert.Equal(AmlError.NotFound, Error(declared, Return(N("OBJ1"))));
        Assert.Equal(7UL, Integer(declared, Store(Int(7), N("ALS0")), Return(N(@"\_SB.DEV0.OBJ1"))));
    }

    [Theory]
    [InlineData("Windows 2015", ulong.MaxValue)]
    [InlineData("Windows 2022", ulong.MaxValue)]
    [InlineData("Linux", 0)]
    [InlineData("Module Device", 0)]
    public void OsiAnswersAsWindowsDoes(string name, ulong expected) =>
        Assert.Equal(expected, Integer(Return(Join(N(@"\_OSI"), Str(name)))));

    [Fact]
    public void AHalfWrittenTableKeepsWhatIsGood()
    {
        var interpreter = Loaded(
            Named("OBJ0", One),
            Device("BAD0", Named("OBJ1", One), Store(One, N("NONE"))),
            Store(One, N("NONE")),
            Device("GOOD", Named("OBJ2", Int(2))));
        Assert.Equal([AmlError.NotFound, AmlError.NotFound], _host.Problems.Select(problem => problem.Error));
        Assert.Equal(2UL, ((AmlInteger)interpreter.Evaluate(@"\GOOD.OBJ2").Value!).Value);
    }

    [Fact]
    public void InitialisationFollowsStatus()
    {
        static byte[] Counts(string name, params byte[][] more) =>
            Device(name, Join(more), Method("_INI", 0, Op(AmlOp.Increment, N(@"\CNT0")), Op(AmlOp.Concatenate, N(@"\ORDR"), Str(name), N(@"\ORDR"))));
        var interpreter = Loaded(
            Named("CNT0", Zero),
            Named("ORDR", Str("")),
            Method("_INI", 0, Store(Str("R"), N("ORDR"))),
            Scope(
                @"\_SB",
                Method("_INI", 0, Op(AmlOp.Concatenate, N(@"\ORDR"), Str("S"), N(@"\ORDR"))),
                Counts("DEV0", Counts("DEV1")),
                Counts("GONE", Named("_STA", Zero), Counts("NOT0")),
                Counts("BUS0", Named("_STA", Int(8)), Counts("DEV2")),
                Counts("BAD0", Method("_STA", 0, Return(N("NONE")))),
                Counts("DEV3", Named("_STA", Int(15)))));
        Assert.Equal(7, interpreter.Initialize());
        Assert.Equal("RSDEV0DEV1DEV2DEV3", interpreter.Evaluate(@"\ORDR").Value!.ToString());
        Assert.Equal(AmlError.NotFound, Assert.Single(_host.Problems).Error);
    }

    // ---- Fields -------------------------------------------------------------------------------------------------------

    [Fact]
    public void RegionFieldsReadAndKeepTheirNeighbours()
    {
        byte[][] declared =
        [
            Region("REG0", AmlSpace.SystemMemory, Int(0x100), Int(16)),
            Field("REG0", 0x01, Entry("LOW0", 4), Entry("MID0", 8), Skip(4), Entry("WIDE", 32), [0x01, 0x03, 0x00], Entry("DWRD", 32)),
        ];
        new byte[] { 0x21, 0x43, 0x65, 0x87, 0xA9, 0xCB, 0, 0, 0x44, 0x33, 0x22, 0x11 }.CopyTo(_host.Memory, 0x100);
        Assert.Equal(0x1UL, Integer(declared, Return(N("LOW0"))));
        Assert.Equal(0x32UL, Integer(declared, Return(N("MID0"))));
        Assert.Equal(0xCBA98765UL, Integer(declared, Return(N("WIDE"))));
        Integer(declared, Store(Int(0xFF), N("MID0")), Return(Zero));
        Assert.Equal([0xF1, 0x4F, 0x65], _host.Memory[0x100..0x103]);
        _host.Accesses.Clear();
        Integer(declared, Return(N("DWRD")));
        // Bits 48 to 80 in units of 4 bytes: two of them.
        Assert.Equal(["r4@104", "r4@108"], _host.Accesses);
    }

    [Theory]
    [InlineData(0x01, 0xAB, "r1@0 w1@0")]
    [InlineData(0x21, 0xFB, "w1@0")]
    [InlineData(0x41, 0x0B, "w1@0")]
    public void TheUpdateRuleDecidesTheOtherBits(byte flags, byte expected, string accesses)
    {
        _host.Memory[0] = 0xAC;
        Integer([Region("REG0", AmlSpace.SystemMemory, Zero, One), Field("REG0", flags, Entry("LOW0", 4))], Store(Int(0xB), N("LOW0")), Return(Zero));
        Assert.Equal(expected, _host.Memory[0]);
        Assert.Equal(accesses, string.Join(' ', _host.Accesses));
    }

    [Fact]
    public void AFieldWiderThanAnIntegerIsABuffer()
    {
        byte[][] declared = [Region("REG0", AmlSpace.SystemMemory, Zero, Int(16)), Field("REG0", 0x01, Skip(8), Entry("BIG0", 72))];
        for (var i = 0; i < 16; i++)
            _host.Memory[i] = (byte)i;
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9], Buffer(declared, Return(N("BIG0"))));
        Integer(declared, Store(Bytes(0xAA, 0xBB), N("BIG0")), Return(Zero));
        Assert.Equal([0, 0xAA, 0xBB, 0, 0, 0, 0, 0, 0, 0, 10], _host.Memory[..11]);
    }

    [Fact]
    public void IndexAndBankFieldsWriteTheirRegisterFirst()
    {
        byte[][] declared =
        [
            Region("REG0", AmlSpace.SystemMemory, Int(0x10), Int(4)),
            Field("REG0", 0x01, Entry("IDX0", 8), Entry("DAT0", 8), Entry("BNK0", 8)),
            Block(AmlOp.IndexField, N("IDX0"), N("DAT0"), [0x01], Skip(8), Entry("IFD0", 16)),
            Block(AmlOp.BankField, N("REG0"), N("BNK0"), Int(5), [0x01], Skip(24), Entry("BFD0", 8)),
        ];
        Integer(declared, Return(N("IFD0")));
        Assert.Equal(["w1@10", "r1@11", "w1@10", "r1@11"], _host.Accesses);
        Assert.Equal(2, _host.Memory[0x10]);
        _host.Accesses.Clear();
        Integer(declared, Store(Int(9), N("BFD0")), Return(Zero));
        Assert.Equal(["w1@12", "w1@13"], _host.Accesses);
        Assert.Equal([5, 9], _host.Memory[0x12..0x14]);
    }

    [Fact]
    public void ABankOrIndexThatItsRegisterCannotHoldIsRefused()
    {
        byte[][] declared =
        [
            Region("REG0", AmlSpace.SystemMemory, Int(0x10), Int(4)),
            Field("REG0", 0x01, Entry("SEL0", 2), Skip(6), Entry("DAT0", 8)),
            Block(AmlOp.IndexField, N("SEL0"), N("DAT0"), [0x01], Skip(32), Entry("IFD0", 8)),
            Block(AmlOp.BankField, N("REG0"), N("SEL0"), Int(4), [0x01], Skip(24), Entry("BFD0", 8)),
        ];
        Assert.Equal(AmlError.RegisterLimit, Error(declared, Return(N("IFD0"))));
        Assert.Equal(AmlError.RegisterLimit, Error(declared, Store(One, N("BFD0"))));
        Assert.Empty(_host.Accesses);
    }

    [Fact]
    public void BufferFieldsWriteIntoTheirBuffer()
    {
        byte[][] declared =
        [
            Named("BUF0", Bytes(0, 0, 0, 0)),
            Op(AmlOp.CreateWordField, N("BUF0"), One, N("WRD0")),
            Op(AmlOp.CreateField, N("BUF0"), Int(4), Int(4), N("NIB0")),
            Op(AmlOp.CreateBitField, N("BUF0"), Int(31), N("TOP0")),
        ];
        Assert.Equal([0xF0, 0x34, 0x12, 0x80], Buffer(
            declared, Store(Int(0x1234), N("WRD0")), Store(Ones, N("NIB0")), Store(One, N("TOP0")), Return(N("BUF0"))));
        Assert.Equal([0], Buffer(declared, Return(N("NIB0"))));
        // The field follows the buffer when all of it is stored to.
        Assert.Equal(0x0302UL, Integer(declared, Store(Bytes(1, 2, 3, 4), N("BUF0")), Return(N("WRD0"))));
        Assert.Equal(AmlError.BufferLimit, Error(declared, Op(AmlOp.CreateDWordField, N("BUF0"), One, N("DWD0"))));
        Assert.Equal(AmlError.BufferLimit, Error(declared, Op(AmlOp.CreateDWordField, N("BUF0"), Ones, N("DWD0"))));
    }

    [Fact]
    public void ARegionIsPlacedWhenItIsFirstUsed()
    {
        _host.Memory[0x20] = 7;
        Assert.Equal(7UL, Integer(
            [
                Method("BASE", 1, Return(Op(AmlOp.ShiftLeft, Arg(0), N("LATE"), None))),
                Region("REG0", AmlSpace.SystemMemory, Join(N("BASE"), One), Int(4)),
                Field("REG0", 0x01, Entry("FLD0", 8)),
            ],
            [Named("LATE", Int(5))],
            Return(N("FLD0"))));
    }

    [Fact]
    public void InitialisationPlacesTheRegions()
    {
        // What the place is made from changes afterwards; the region stays.
        byte[][] declared =
        [
            Named("BASE", Int(0x20)), Region("REG0", AmlSpace.SystemMemory, N("BASE"), Int(4)), Field("REG0", 0x01, Entry("FLD0", 8)),
            Method("_INI", 0, Store(Int(0x30), N("BASE"))), Method("MAIN", 0, Return(N("FLD0"))),
        ];
        _host.Memory[0x20] = 7;
        var interpreter = new AmlInterpreter(_host);
        Assert.Equal(AmlError.None, interpreter.Load(Table("DSDT", 2, "TEST", Join(declared))).Error);
        interpreter.Initialize();
        Assert.Equal(7UL, ((AmlInteger)interpreter.Evaluate("MAIN").Value!).Value);
        Assert.Empty(_host.Problems);
    }

    [Fact]
    public void ARegionPastTheLastAddressIsUsableUpToIt()
    {
        byte[][] declared = [Region("REG0", AmlSpace.SystemMemory, Int(ulong.MaxValue - 1), Int(4)), Field("REG0", 0x01, Skip(16), Entry("FLD0", 8))];
        Assert.Equal(AmlError.RegionLimit, Error(declared, Return(N("FLD0"))));
        Assert.Empty(_host.Accesses);
    }

    [Fact]
    public void RegionAccessesStayInTheRegion()
    {
        byte[][] declared = [Region("REG0", AmlSpace.SystemMemory, Zero, Int(2)), Field("REG0", 0x03, Entry("FLD0", 8)), Field("REG0", 0x01, Skip(16), Entry("FLD1", 8))];
        Assert.Equal(AmlError.RegionLimit, Error(declared, Return(N("FLD0"))));
        Assert.Equal(AmlError.RegionLimit, Error(declared, Return(N("FLD1"))));
        Assert.Equal(AmlError.NoHandler, Error(
            [Region("REG0", AmlSpace.SystemIo, Zero, Int(2)), Field("REG0", 0x01, Entry("FLD0", 8))], Return(N("FLD0"))));
        Assert.Empty(_host.Accesses);
    }

    [Fact]
    public void ADataTableRegionReadsItsTableOnly()
    {
        _host.Tables.Add(Table("OEM1", 1, "PLATFORM", [0x5A]));
        byte[][] declared =
        [
            Op(AmlOp.DataTableRegion, N("REG0"), Str("OEM1"), Str(""), Str("")), Field("REG0", 0x01, Skip(36 * 8), Entry("FLD0", 8)),
        ];
        Assert.Equal(0x5AUL, Integer(declared, Return(N("FLD0"))));
        Assert.Equal(AmlError.Refused, Error(declared, Store(One, N("FLD0"))));
    }

    // ---- Mutexes, events, time, notifications ---------------------------------------------------------------------------

    [Fact]
    public void MutexesFollowTheirLevels()
    {
        static byte[] Acquire(string name) => Op(AmlOp.Acquire, N(name), [0xFF, 0xFF]);
        static byte[] Release(string name) => Op(AmlOp.Release, N(name));
        byte[][] declared = [Op(AmlOp.Mutex, N("MTX1"), [1]), Op(AmlOp.Mutex, N("MTX2"), [2]), Serialized("LOW0", 0, 1, Return(One))];
        Assert.Equal(0UL, Integer(declared, Acquire("MTX1"), Acquire("MTX2"), Acquire("MTX2"), Release("MTX2"), Release("MTX2"), Release("MTX1"), Return(Zero)));
        Assert.Equal(AmlError.MutexOrder, Error(declared, Acquire("MTX2"), Acquire("MTX1")));
        // Two of one level, released in the order they were taken: the level still goes back to 0.
        byte[][] twins = [.. declared, Op(AmlOp.Mutex, N("MTXA"), [2]), Op(AmlOp.Mutex, N("MTX0"), [0])];
        Assert.Equal(0UL, Integer(twins, Acquire("MTX2"), Acquire("MTXA"), Release("MTX2"), Release("MTXA"), Return(Op(AmlOp.Acquire, N("MTX0"), [0, 0]))));
        Assert.Equal(AmlError.MutexOrder, Error(declared, Acquire("MTX1"), Acquire("MTX2"), Release("MTX1")));
        Assert.Equal(AmlError.MutexNotAcquired, Error(declared, Release("MTX1")));
        Assert.Equal(AmlError.MutexOrder, Error(declared, Acquire("MTX2"), N("LOW0")));
        // A serialized method that leaves a mutex taken puts the level back all the same, so that others can be called.
        byte[][] helper = [.. declared, Serialized("TAKE", 0, 0, Acquire("MTX2"))];
        Assert.Equal(1UL, Integer(helper, N("TAKE"), Return(N("LOW0"))));
    }

    [Fact]
    public void AMutexHeldByAnotherEvaluationTimesOut()
    {
        var interpreter = Loaded(
            Op(AmlOp.Mutex, N("MTX0"), [0]),
            Method("HOLD", 0, Op(AmlOp.Acquire, N("MTX0"), [0xFF, 0xFF]), Op(AmlOp.Sleep, Int(100))),
            Method("TRY0", 0, Return(Op(AmlOp.Acquire, N("MTX0"), [10, 0]))));
        AmlResult inside = default;
        _host.WhileAsleep = () => inside = interpreter.Evaluate(@"\TRY0");
        Assert.Equal(AmlError.None, interpreter.Evaluate(@"\HOLD").Error);
        Assert.Equal(ulong.MaxValue, ((AmlInteger)inside.Value!).Value);
        // HOLD never released it, but its evaluation has ended.
        Assert.Equal(0UL, ((AmlInteger)interpreter.Evaluate(@"\TRY0").Value!).Value);
        Assert.Equal(0, _host.Entered);
    }

    [Fact]
    public void EventsCountAndTimeOut()
    {
        byte[][] declared = [Op(AmlOp.Event, N("EVT0"))];
        Assert.Equal(0UL, Integer(declared, Op(AmlOp.Signal, N("EVT0")), Return(Op(AmlOp.Wait, N("EVT0"), Int(10)))));
        Assert.Equal(ulong.MaxValue, Integer(declared, Op(AmlOp.Signal, N("EVT0")), Op(AmlOp.Reset, N("EVT0")), Return(Op(AmlOp.Wait, N("EVT0"), Int(10)))));
        Assert.Equal(AmlError.Deadline, Error(declared, Op(AmlOp.Wait, N("EVT0"), Int(0xFFFF))));
    }

    [Fact]
    public void SleepNotifyDebugAndFatalReachTheHost()
    {
        Integer(
            [Device("DEV0")],
            Op(AmlOp.Sleep, Int(50)),
            Op(AmlOp.Sleep, Ones),
            Op(AmlOp.Notify, N("DEV0"), Int(0x80)),
            Store(Str("hello"), Debug),
            Op(AmlOp.Fatal, [1], [2, 0, 0, 0], Int(3)),
            Return(Zero));
        Assert.Equal(50 + AmlLimits.SleepMilliseconds, _host.Slept);
        Assert.Equal([@"\DEV0 80"], _host.Notifications);
        Assert.Equal(["\"hello\"", "fatal 1 2 3"], _host.Output);
        Assert.Equal(AmlError.OperandValue, Error(Op(AmlOp.Stall, Int(256))));
        Assert.Equal(AmlError.OperandType, Error([Named("OBJ0", One)], Op(AmlOp.Notify, N("OBJ0"), One)));
    }

    // ---- Tables -------------------------------------------------------------------------------------------------------

    [Fact]
    public void LoadTableAddsAFirmwareTableAndSetsItsParameter()
    {
        _host.Tables.Add(Table("OEM1", 2, "EXTRA", Named("OBJ1", Zero), Method("GET1", 0, Return(N("OBJ1")))));
        Assert.Equal(9UL, Integer(
            [Device("DEV0")],
            Op(AmlOp.LoadTable, Str("OEM1"), Str(""), Str("EXTRA"), Str(@"\DEV0"), Str("OBJ1"), Int(9)),
            Return(N(@"\DEV0.GET1"))));
        Assert.Equal(0UL, Integer(Return(Op(AmlOp.LoadTable, Str("NONE"), Str(""), Str(""), Str(""), Str(""), Zero))));
        // A name may be a buffer, which becomes text; that is no signature, but it can be an id that nothing has.
        Assert.Equal(AmlError.BadTable, Error(Return(Op(AmlOp.LoadTable, Bytes(1, 2, 3, 4), Str(""), Str(""), Str(""), Str(""), Zero))));
        Assert.Equal(0UL, Integer(Return(Op(AmlOp.LoadTable, Str("NONE"), Bytes(1), Str(""), Str(""), Str(""), Zero))));
    }

    [Fact]
    public void ATableInABufferIsLoadedAndUnloaded()
    {
        var table = Table("SSDT", 2, "INNER", Named("OBJ1", Int(6)));
        byte[][] declared = [Named("BUF0", Bytes(table)), Named("HNDL", Zero)];
        Assert.Equal(6UL, Integer(declared, Op(AmlOp.Load, N("BUF0"), N("HNDL")), Return(N(@"\OBJ1"))));
        Assert.Equal(0UL, Integer(
            declared, Op(AmlOp.Load, N("BUF0"), N("HNDL")), Op(AmlOp.Unload, N("HNDL")), Return(Op(AmlOp.CondRefOf, N(@"\OBJ1"), None))));
        table[^1] ^= 1;
        Assert.Equal(AmlError.BadTable, Error([Named("BUF0", Bytes(table)), Named("HNDL", Zero)], Op(AmlOp.Load, N("BUF0"), N("HNDL"))));
    }

    [Fact]
    public void ATableInMemoryIsLoaded()
    {
        var table = Table("SSDT", 2, "INNER", Named("OBJ1", Int(6)));
        table.CopyTo(_host.Memory, 0x200);
        Assert.Equal(6UL, Integer(
            [Region("REG0", AmlSpace.SystemMemory, Int(0x200), Int((ulong)table.Length))],
            Op(AmlOp.Load, N("REG0"), Local(0)),
            Return(N(@"\OBJ1"))));
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------

    private AmlInterpreter Loaded(params byte[][] body)
    {
        var interpreter = new AmlInterpreter(_host);
        var loaded = interpreter.Load(Dsdt(body));
        Assert.True(loaded.Error == AmlError.None, $"{loaded.Error} {loaded.Where}");
        return interpreter;
    }

    private AmlResult Run(byte revision, byte[][] declared, params byte[][] body)
    {
        var interpreter = new AmlInterpreter(_host);
        var loaded = interpreter.Load(Table("DSDT", revision, "TESTDSDT", [.. declared, Method("MAIN", 0, body)]));
        Assert.True(loaded.Error == AmlError.None, $"{loaded.Error} {loaded.Where}");
        Assert.Empty(_host.Problems);
        var result = interpreter.Evaluate(@"\MAIN");
        Assert.Equal(0, _host.Entered);
        return result;
    }

    private T Value<T>(byte[][] declared, byte[][] body)
        where T : AmlObject
    {
        var result = Run(2, declared, body);
        Assert.True(result.Error == AmlError.None, $"{result.Error} {result.Where}");
        return Assert.IsType<T>(result.Value);
    }

    private ulong Integer(params byte[][] body) => Integer([], body);

    private ulong Integer(byte[][] declared, params byte[][] body) => Value<AmlInteger>(declared, body).Value;

    private ulong Integer(byte[][] declared, byte[][] more, params byte[][] body) => Integer([.. declared, .. more], body);

    private string Text(params byte[][] body) => Text([], body);

    private string Text(byte[][] declared, params byte[][] body) => Value<AmlString>(declared, body).ToString();

    private byte[] Buffer(params byte[][] body) => Buffer([], body);

    private byte[] Buffer(byte[][] declared, params byte[][] body) => Value<AmlBuffer>(declared, body).Data;

    private AmlError Error(params byte[][] body) => Error([], body);

    private AmlError Error(byte[][] declared, params byte[][] body)
    {
        var result = Run(2, declared, body);
        Assert.Null(result.Value);
        return result.Error;
    }
}
