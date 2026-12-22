using DotKernel.AcpiSubsystem.Aml;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;
using static DotKernel.Tests.Host.Infrastructure.Asl;

namespace DotKernel.Tests.Host;

/// <summary>Bytecode that is wrong or hostile (#62): it fails with an error, in bounded time, stack and memory.</summary>
public sealed class AmlContainmentTests
{
    private readonly AmlTestHost _host = new();

    [Fact]
    public void ALoopWithoutEndIsStopped() => Fails(AmlError.LoopTimeout, While(One));

    [Fact]
    public void RecursionWithoutEndIsStopped() => Fails(AmlError.CallDepth, N("MAIN"));

    [Fact]
    public void ManyLoopsAreStoppedByTheEvaluationsOwnLimit() =>
        Fails(AmlError.Deadline, [.. Enumerable.Repeat(
            Join(Store(Int(10), Local(0)), While(Op(AmlOp.Decrement, Local(0)), Op(AmlOp.Sleep, Ones))), 5)]);

    [Theory]
    [InlineData(AmlOp.RefOf)]
    [InlineData(AmlOp.LogicalNot)]
    [InlineData(AmlOp.DerefOf)]
    [InlineData(AmlOp.Return)]
    [InlineData(AmlOp.SizeOf)]
    public void DeepTermsAreStopped(int opcode)
    {
        var deep = Enumerable.Repeat((byte)opcode, 200_000).Append((byte)0).ToArray();
        // As a method's code, as a table's own, and as a region's place, which is passed over first.
        Fails(opcode == AmlOp.SizeOf ? AmlError.BadOpcode : AmlError.Nesting, deep);
        OnItsStack(() => new AmlInterpreter(_host).Load(Dsdt(deep)));
        OnItsStack(() => new AmlInterpreter(_host).Load(Dsdt(Region("REG0", AmlSpace.SystemMemory, deep, One))));
    }

    [Fact]
    public void DeepBlocksAreStopped()
    {
        var block = One;
        for (var i = 0; i < 3000; i++)
            block = If(One, block);
        Fails(AmlError.Nesting, block);
    }

    [Fact]
    public void HugeObjectsAreRefused()
    {
        Fails(AmlError.TooLarge, Block(AmlOp.Buffer, Ones));
        Fails(AmlError.TooLarge, Block(AmlOp.VariablePackage, Ones));
        // A string that doubles until it is too long.
        Fails(AmlError.TooLarge, Store(Str("0123456789ABCDEF"), Local(0)), While(One, Op(AmlOp.Concatenate, Local(0), Local(0), Local(0))));
        // A package that holds itself twice, over and over.
        Fails(AmlError.TooLarge, Store(Package(One, One), Local(0)), While(One, Store(Block(AmlOp.Package, [2], Local(0), Local(0)), Local(0))));
    }

    [Fact]
    public void AFailureLeavesTheInterpreterUsable()
    {
        var interpreter = new AmlInterpreter(_host);
        interpreter.Load(Dsdt(
            Op(AmlOp.Mutex, N("MTX0"), [3]),
            Serialized("FAIL", 0, 1, Op(AmlOp.Acquire, N("MTX0"), [0xFF, 0xFF]), Named("TMP0", One), Store(One, N("NONE"))),
            Method("TEST", 0, Return(Op(AmlOp.Acquire, N("MTX0"), [0, 0])))));
        for (var i = 0; i < 3; i++)
        {
            var failed = interpreter.Evaluate(@"\FAIL");
            Assert.Equal(AmlError.NotFound, failed.Error);
            Assert.StartsWith(@"\FAIL at offset", failed.Where);
        }

        Assert.Equal(0UL, ((AmlInteger)interpreter.Evaluate(@"\TEST").Value!).Value);
        Assert.Null(interpreter.Find(@"\FAIL.TMP0"));
        Assert.Equal(0, _host.Entered);
    }

    [Fact]
    public void TwoEvaluationsInOneMethodTakeTurnsAfterTheyClash()
    {
        var interpreter = new AmlInterpreter(_host);
        interpreter.Load(Dsdt(Method("BOTH", 0, Named("TMP0", One), Op(AmlOp.Sleep, Int(5)), Return(N("TMP0")))));
        AmlResult inside = default;
        _host.WhileAsleep = () => inside = interpreter.Evaluate(@"\BOTH");
        Assert.Equal(AmlError.None, interpreter.Evaluate(@"\BOTH").Error);
        Assert.Equal(AmlError.AlreadyExists, inside.Error);
        Assert.True(((AmlMethod)interpreter.Find(@"\BOTH")!.Object!).IsSerialized);
        Assert.Equal(AmlError.None, interpreter.Evaluate(@"\BOTH").Error);
    }

    [Fact]
    public void ABadTableIsNotLoaded()
    {
        var good = Dsdt(Named("OBJ0", One));
        foreach (var bad in new[] { [], good[..20], good[..^1], [.. good, 0], Changed(good, 5, 0xFF), Changed(good, 40, 1) })
        {
            var interpreter = new AmlInterpreter(_host);
            Assert.Equal(AmlError.BadTable, interpreter.Load(bad).Error);
            Assert.Equal(0, interpreter.TableCount);
        }
    }

    [Fact]
    public void ACutTableNeverThrows()
    {
        var whole = Sample();
        for (var length = AmlTables.HeaderBytes; length < whole.Length; length++)
        {
            var cut = whole[..length];
            BitConverter.GetBytes((uint)length).CopyTo(cut, AmlTables.LengthOffset);
            Exercise(cut);
        }
    }

    // Seeded, so that a failure can be repeated.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AChangedTableNeverThrows(int seed)
    {
        var random = new Random(seed);
        var whole = Sample();
        for (var round = 0; round < 5000; round++)
        {
            var changed = (byte[])whole.Clone();
            for (var changes = random.Next(1, 8); changes > 0; changes--)
                changed[random.Next(AmlTables.HeaderBytes, changed.Length)] = (byte)random.Next(256);
            try
            {
                Exercise(changed);
            }
            catch (Exception error)
            {
                Assert.Fail($"seed {seed}, round {round}: {error}");
            }
        }
    }

    private void Fails(AmlError expected, params byte[][] body)
    {
        var interpreter = new AmlInterpreter(_host);
        interpreter.Load(Dsdt(Method("MAIN", 0, [.. body, Named("DONE", One)])));
        AmlResult result = default;
        OnItsStack(() => result = interpreter.Evaluate(@"\MAIN"));
        Assert.Equal(expected, result.Error);
        Assert.Equal(0, _host.Entered);
    }

    private void Exercise(byte[] table)
    {
        Seal(table);
        var host = new AmlTestHost();
        var interpreter = new AmlInterpreter(host);
        interpreter.Load(table);
        interpreter.Initialize();
        for (var i = 0; i < interpreter.Names.Root.ChildCount; i++)
        {
            var node = interpreter.Names.Root.Child(i);
            if (node.Object is AmlMethod { Native: null } method)
                interpreter.Evaluate(node, [.. Enumerable.Range(0, method.Arguments).Select(_ => (AmlObject)new AmlInteger(3))]);
        }

        Assert.Equal(0, host.Entered);
    }

    // The stack an evaluating thread has in the ACPI subsystem.
    private static void OnItsStack(Action work)
    {
        Exception? error = null;
        var thread = new Thread(() => error = Record.Exception(work), (int)AmlLimits.StackBytes);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    private static byte[] Changed(byte[] table, int at, byte value)
    {
        var changed = (byte[])table.Clone();
        changed[at] ^= value;
        return changed;
    }

    // Some of everything, so that a changed byte reaches most of the interpreter.
    private static byte[] Sample() => Dsdt(
        Named("INT0", Int(0x1234)),
        Named("STR0", Str("hello")),
        Named("BUF0", Bytes(1, 2, 3, 4, 5, 6, 7, 8, 9)),
        Named("PKG0", Package(Int(1), Str("two"), Bytes(3), Package(N("INT0"), N("LATE")))),
        Op(AmlOp.Mutex, N("MTX0"), [1]),
        Op(AmlOp.Event, N("EVT0")),
        Region("REG0", AmlSpace.SystemMemory, Int(0x100), Int(0x40)),
        Field("REG0", 0x11, Entry("FLD0", 4), Entry("FLD1", 13), Skip(7), [0x01, 0x03, 0x00], Entry("FLD2", 32), Entry("FLD3", 80)),
        Block(AmlOp.IndexField, N("FLD0"), N("FLD1"), [0x01], Entry("IFD0", 16)),
        Block(AmlOp.BankField, N("REG0"), N("FLD0"), Int(2), [0x02], Entry("BFD0", 9)),
        Op(AmlOp.CreateWordField, N("BUF0"), Int(2), N("BUFW")),
        Op(AmlOp.CreateField, N("BUF0"), Int(5), Int(30), N("BUFF")),
        Device("DEV0", Named("_HID", Str("PNP0A03")), Method("_STA", 0, Return(Int(15))), Method("_INI", 0, Store(One, N("FLD1")))),
        Block(AmlOp.Processor, N("CPU0"), [1, 0, 0, 0, 0, 6]),
        Block(AmlOp.PowerResource, N("PWR0"), [0, 0, 0], Method("_ON", 0)),
        Block(AmlOp.ThermalZone, N("THM0"), Named("_CRT", Int(3000))),
        Op(AmlOp.Alias, N("INT0"), N("ALS0")),
        Named("LATE", Int(5)),
        Method(
            "MTH0", 2,
            Store(Arg(0), Local(0)),
            While(
                Local(0),
                Op(AmlOp.Decrement, Local(0)),
                If(Op(AmlOp.LogicalEqual, Local(0), One), Op(AmlOp.Continue)),
                Else(Op(AmlOp.Add, Local(0), Arg(1), N("INT0")))),
            Op(AmlOp.Divide, Int(100), Int(7), Local(1), Local(2)),
            Return(Op(AmlOp.Concatenate, N("STR0"), Op(AmlOp.ToHexString, Local(1), None), None))),
        Serialized(
            "MTH1", 1, 1,
            Op(AmlOp.Acquire, N("MTX0"), [10, 0]),
            Store(Op(AmlOp.DerefOf, Op(AmlOp.Index, N("PKG0"), Int(3), None)), Local(0)),
            Store(Op(AmlOp.DerefOf, Op(AmlOp.Index, Local(0), One, None)), N("FLD2")),
            Store(N("FLD3"), N("BUFF")),
            Store(N("IFD0"), N("BFD0")),
            Op(AmlOp.Mid, N("BUF0"), One, Int(3), Local(3)),
            Op(AmlOp.ToStringOp, N("BUF0"), Ones, Local(4)),
            Op(AmlOp.Match, N("PKG0"), [1], One, [0], Zero, Zero),
            Op(AmlOp.Signal, N("EVT0")),
            Op(AmlOp.Wait, N("EVT0"), Int(5)),
            Op(AmlOp.CondRefOf, N("DEV0"), Local(5)),
            Op(AmlOp.Notify, N("DEV0"), One),
            N("MTH0"), Int(3), Int(4),
            Op(AmlOp.Release, N("MTX0")),
            Return(Op(AmlOp.SizeOf, N("BUF0")))));
}
