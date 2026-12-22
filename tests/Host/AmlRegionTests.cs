using DotKernel.AcpiSubsystem.Aml;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;
using static DotKernel.Tests.Host.Infrastructure.Asl;

namespace DotKernel.Tests.Host;

/// <summary>
/// Operation regions (#63): which PCI function a configuration-space region is in, <c>_REG</c>, and how an access is
/// fitted to what the kernel does at once.
/// </summary>
public sealed class AmlRegionTests
{
    private const uint PciExpressHost = 0x080A_D041;

    private readonly AmlTestHost _host = new() { Pci = [] };

    private static byte[] Configuration(string name = "CFG0", int start = 0x60) =>
        Join(Region(name, AmlSpace.PciConfig, Int((ulong)start), Int(16)), Field(name, 0x01, Entry("REG0", 8)));

    private static ulong Function(ulong segment, ulong bus, ulong device, ulong function) => segment << 28 | bus << 20 | device << 15 | function << 12;

    private AmlInterpreter Loaded(params byte[][] body)
    {
        var interpreter = new AmlInterpreter(_host);
        Assert.Equal(AmlError.None, interpreter.Load(Dsdt(body)).Error);
        Assert.Empty(_host.Problems);
        return interpreter;
    }

    private static ulong Number(AmlResult result)
    {
        Assert.True(result.Error == AmlError.None, $"{result.Error} {result.Where}");
        return ((AmlInteger)result.Value!).Value;
    }

    [Fact]
    public void AFunctionComesFromItsHostBridgeAndItsAddress()
    {
        _host.Pci![Function(2, 0x40, 31, 3) + 0x60] = 0xAB;
        var interpreter = Loaded(Scope(
            @"\_SB",
            Device(
                "PCI0",
                Named("_HID", Int(PciExpressHost)),
                Named("_SEG", Int(2)),
                Method("_BBN", 0, Return(Int(0x40))),
                Named("_ADR", Zero),
                Device("LPC0", Named("_ADR", Int(0x001F_0003)), Configuration()))));
        Assert.Equal(0xABUL, Number(interpreter.Evaluate(@"\_SB.PCI0.LPC0.REG0")));
        Assert.Equal([$"r1@pci:{Function(2, 0x40, 31, 3) + 0x60:X}"], _host.Accesses);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(0x81)]      // a bridge that is one of several functions
    public void ABridgesBusIsReadFromTheBridge(int headerType)
    {
        var port = Function(0, 0, 28, 4);
        _host.Pci![port + 0x0E] = (ulong)headerType;
        _host.Pci[port + 0x19] = 7;
        _host.Pci[Function(0, 7, 0, 0) + 0x60] = 0x55;
        var interpreter = Loaded(Scope(
            @"\_SB",
            Device(
                "PCI0",
                Named("_CID", Str("PNP0A03")),
                Device("RP05", Named("_ADR", Int(0x001C_0004)), Device("CARD", Named("_ADR", Zero), Configuration())))));
        Assert.Equal(0x55UL, Number(interpreter.Evaluate(@"\_SB.PCI0.RP05.CARD.REG0")));
        // The way there is looked up once.
        _host.Accesses.Clear();
        Number(interpreter.Evaluate(@"\_SB.PCI0.RP05.CARD.REG0"));
        Assert.Single(_host.Accesses);
    }

    [Fact]
    public void ARegionInAMethodIsInTheMethodsDevice()
    {
        _host.Pci![Function(0, 0, 2, 0) + 0x60] = 9;
        var interpreter = Loaded(Device(
            "GFX0", Named("_ADR", Int(0x0002_0000)), Method("READ", 0, Configuration(), Return(N("REG0")))));
        Assert.Equal(9UL, Number(interpreter.Evaluate(@"\GFX0.READ")));
    }

    [Theory]
    [InlineData(0x0020_0000)]       // device 32
    [InlineData(0x0000_0008)]       // function 8
    [InlineData(0xFFFF)]            // every function
    public void AnAddressThatIsNoFunctionFails(uint address)
    {
        var interpreter = Loaded(Device("DEV0", Named("_ADR", Int(address)), Configuration()));
        Assert.Equal(AmlError.OperandValue, interpreter.Evaluate(@"\DEV0.REG0").Error);
        Assert.Empty(_host.Accesses);
    }

    [Fact]
    public void ARegionCannotRunIntoTheNextFunction()
    {
        var interpreter = Loaded(Device("DEV0", Named("_ADR", Zero), Configuration(start: 0x1000)));
        Assert.Equal(AmlError.RegionLimit, interpreter.Evaluate(@"\DEV0.REG0").Error);
        Assert.Empty(_host.Accesses);
    }

    [Fact]
    public void AnAddressThatReadsItsOwnRegionEnds()
    {
        var interpreter = Loaded(Device("DEV0", Configuration(), Method("_ADR", 0, Return(N("REG0")))));
        Assert.Equal(AmlError.CallDepth, interpreter.Evaluate(@"\DEV0.REG0").Error);
    }

    [Fact]
    public void RegTellsEachDeviceWithSuchARegionOnce()
    {
        static byte[] Reg() => Method("_REG", 2,
            Op(AmlOp.Increment, N(@"\CNT0")), Store(Op(AmlOp.Add, Op(AmlOp.Multiply, [(byte)AmlOp.Arg0], Int(16), Zero), [(byte)(AmlOp.Arg0 + 1)], Zero), N(@"\SEEN")));
        var interpreter = Loaded(
            Named("CNT0", Zero),
            Named("SEEN", Zero),
            Named("INIS", Zero),
            Device("DEV0", Configuration("CFG0"), Region("CFG1", AmlSpace.PciConfig, Zero, One), Reg(), Method("_INI", 0, Store(N(@"\CNT0"), N(@"\INIS")))),
            Device("DEV1", Region("MEM0", AmlSpace.SystemMemory, Zero, One), Reg()),
            Device("DEV2", Region("EC00", AmlSpace.EmbeddedController, Zero, One), Reg()));
        interpreter.Initialize();
        Assert.Empty(_host.Problems);
        Assert.Equal(1UL, Number(interpreter.Evaluate(@"\CNT0")));
        Assert.Equal(0x21UL, Number(interpreter.Evaluate(@"\SEEN")));
        // Before the device's own _INI.
        Assert.Equal(1UL, Number(interpreter.Evaluate(@"\INIS")));
        interpreter.Connect(AmlSpace.EmbeddedController);
        Assert.Equal(0x31UL, Number(interpreter.Evaluate(@"\SEEN")));
    }

    // ---- Fitting an access to the kernel ------------------------------------------------------------------------------

    private readonly List<string> _parts = [];

    // Gives each byte its address's low byte, and refuses what `isRefused` says.
    private AmlAccessor Kernel(Func<ulong, bool>? isRefused = null) => (AmlSpace _, ulong address, int bytes, bool write, ref ulong value) =>
    {
        _parts.Add($"{(write ? "w" : "r")}{bytes}@{address:X}{(write ? "=" + value.ToString("X") : string.Empty)}");
        if (isRefused != null && Enumerable.Range(0, bytes).Any(i => isRefused(address + (ulong)i)))
            return AmlAccess.Refused;
        if (!write)
            value = Enumerable.Range(0, bytes).Aggregate(0UL, (all, i) => all | (address + (ulong)i & 0xFF) << (8 * i));
        return AmlAccess.Done;
    };

    private ulong Read(AmlSpace space, ulong address, int bytes, Func<ulong, bool>? isRefused = null)
    {
        ulong value = 0xFFFF;
        Assert.Equal(AmlError.None, AmlRegionAccess.Access(Kernel(isRefused), space, address, bytes, false, ref value, out _));
        return value;
    }

    [Theory]
    [InlineData((int)AmlSpace.SystemMemory, 0x10, 8, "r8@10")]
    [InlineData((int)AmlSpace.SystemMemory, 0x12, 4, "r1@12 r1@13 r1@14 r1@15")]
    [InlineData((int)AmlSpace.SystemIo, 0x12, 4, "r4@12")]
    [InlineData((int)AmlSpace.SystemIo, 0x10, 8, "r4@10 r4@14")]
    [InlineData((int)AmlSpace.PciConfig, 0x60, 8, "r4@60 r4@64")]
    [InlineData((int)AmlSpace.PciConfig, 0x61, 2, "r1@61 r1@62")]
    public void AnAccessIsSplitWhereTheKernelNeedsIt(int space, ulong address, int bytes, string parts)
    {
        var expected = Enumerable.Range(0, bytes).Aggregate(0UL, (all, i) => all | (address + (ulong)i & 0xFF) << (8 * i));
        Assert.Equal(expected, Read((AmlSpace)space, address, bytes));
        Assert.Equal(parts, string.Join(' ', _parts));
    }

    [Fact]
    public void ARefusedPortReadsAsZeroAndTheOthersGoThrough()
    {
        Assert.Equal(0x0000_0080UL, Read(AmlSpace.SystemIo, 0x80, 4, port => port != 0x80));
        _parts.Clear();
        ulong value = 0x4433_2211;
        Assert.Equal(AmlError.None, AmlRegionAccess.Access(Kernel(port => port != 0x80), AmlSpace.SystemIo, 0x80, 4, true, ref value, out var refused));
        Assert.True(refused);
        Assert.Equal("w4@80=44332211 w1@80=11 w1@81=22 w1@82=33 w1@83=44", string.Join(' ', _parts));
    }

    [Theory]
    [InlineData((int)AmlSpace.SystemMemory)]
    [InlineData((int)AmlSpace.PciConfig)]
    public void AnyOtherRefusalFails(int space)
    {
        ulong value = 0;
        Assert.Equal(AmlError.Refused, AmlRegionAccess.Access(Kernel(_ => true), (AmlSpace)space, 0x10, 4, false, ref value, out var refused));
        Assert.True(refused);
        Assert.Single(_parts);
    }

    [Theory]
    [InlineData((int)AmlSpace.EmbeddedController)]
    [InlineData((int)AmlSpace.Cmos)]
    [InlineData(0x80)]
    public void OtherSpacesHaveNoHandler(int space)
    {
        ulong value = 0;
        Assert.Equal(AmlError.NoHandler, AmlRegionAccess.Access(Kernel(), (AmlSpace)space, 0, 1, false, ref value, out _));
        Assert.Empty(_parts);
    }

    [Theory]
    [InlineData(1, (int)AmlError.Refused)]
    [InlineData(2, (int)AmlError.NoAnswer)]
    [InlineData(3, (int)AmlError.NoHandler)]
    public void TheKernelsAnswersAreErrors(int answer, int expected)
    {
        ulong value = 0;
        AmlAccess Answer(AmlSpace space, ulong address, int bytes, bool write, ref ulong read) => (AmlAccess)answer;
        Assert.Equal((AmlError)expected, AmlRegionAccess.Access(Answer, AmlSpace.SystemMemory, 0, 1, false, ref value, out _));
    }
}
