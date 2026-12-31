using DotOS.Abi;
using DotOS.Drivers;
using DotOS.Drivers.BcmGpio;
using DotOS.Interfaces;
using DotOS.ShellSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>The Raspberry Pi's pins (#131) on registers that behave as chapter 6 of Broadcom's manual says.</summary>
public sealed class BcmGpioTests
{
    private readonly SimulatedGpio _chip = new();
    private readonly GpioPins _pins;

    public BcmGpioTests() => _pins = new GpioPins(_chip, () => _chip.Log.Add("settle"));

    [Theory]
    [InlineData(2u)]
    [InlineData(9u)]
    [InlineData(10u)]
    [InlineData(27u)]
    public void AnOutputHasItsLevelBeforeItDrives(uint pin)
    {
        _chip.Functions[pin == 9 ? 8 : 9] = 4;                  // a neighbour in the same register

        Assert.Equal(Status.Ok, _pins.MakeOutput(pin, isHigh: true));

        Assert.Equal([$"set {1u << (int)pin:x}", $"function of {pin} is 1"], _chip.Log);
        Assert.Equal((Status.Ok, PinMode.Output, true), Look(pin));
        Assert.Equal(Status.Ok, _pins.MakeOutput(pin, isHigh: false));
        Assert.Equal((Status.Ok, PinMode.Output, false), Look(pin));
        Assert.Equal(4u, _chip.Functions[pin == 9 ? 8 : 9]);
    }

    [Theory]
    [InlineData(PinPull.None, 0u)]
    [InlineData(PinPull.Down, 1u)]
    [InlineData(PinPull.Up, 2u)]
    public void AnInputIsPulledInTheStepsOfTheManual(PinPull pull, uint written)
    {
        _chip.Functions[17] = 1;

        Assert.Equal(Status.Ok, _pins.MakeInput(17, pull));

        Assert.Equal(["function of 17 is 0", $"pull {written}", "settle", "clock 20000", "settle", "pull 0", "clock 0"], _chip.Log);
        Assert.Equal((Status.Ok, PinMode.Input, false), Look(17));
    }

    [Fact]
    public void PinsOfOtherDevicesAndPinsThatAreNotOnTheHeaderStayAsTheyAre()
    {
        _chip.Functions[14] = 4;
        foreach (var pin in (uint[])[0, 1, 28, 48, 53, 54, uint.MaxValue])
        {
            Assert.Equal(Status.NotFound, _pins.MakeOutput(pin, true));
            Assert.Equal(Status.NotFound, _pins.MakeInput(pin, PinPull.Up));
            Assert.Equal(Status.NotFound, _pins.Read(pin, out _, out _));
        }

        Assert.Equal(Status.AlreadyExists, _pins.MakeOutput(14, true));
        Assert.Equal(Status.AlreadyExists, _pins.MakeInput(14, PinPull.Up));
        Assert.Equal(Status.InvalidArgument, _pins.MakeInput(17, (PinPull)3));
        Assert.Equal((Status.Ok, PinMode.Device, false), Look(14));
        Assert.Empty(_chip.Log);
    }

    [Fact]
    public void TheShellsCommandShowsWhatAPinDoesAfterEachChange()
    {
        _chip.Functions[14] = 4;

        Assert.Equal(["gpio 17: out, high"], Type("gpio 17 high"));
        Assert.Equal(["gpio 17: out, low"], Type("gpio 17 low"));
        Assert.Equal(["gpio 17: in, low"], Type("gpio 17 in"));
        Assert.Equal(["gpio 17: in, low"], Type("gpio 17 in down"));
        Assert.Equal(["gpio 14: in use by a device, low"], Type("gpio 14"));
        Assert.Equal(["gpio 14: in use by a device of the board"], Type("gpio 14 high"));
        Assert.Equal(["gpio 28: no such pin on the header"], Type("gpio 28"));
        var all = Type("gpio");
        Assert.Equal((26, "gpio 2: in, low", "gpio 27: in, low"), (all.Count, all[0], all[^1]));
        _chip.Log.Clear();
        foreach (var wrong in (string[])["gpio x", "gpio 17 on", "gpio 17 in sideways", "gpio 17 high up", "gpio 17 in up now", "gpio -1"])
            Assert.Equal(["gpio, or gpio <pin>, or gpio <pin> high|low, or gpio <pin> in [up|down]"], Type(wrong));
        Assert.Empty(_chip.Log);
    }

    private List<string> Type(string line)
    {
        var lines = new List<string>();
        new GpioCommand(_pins, lines.Add).Run(line.Split(' '));
        return lines;
    }

    private (Status, PinMode, bool) Look(uint pin) => (_pins.Read(pin, out var mode, out var isHigh), mode, isHigh);

    private sealed class SimulatedGpio : RegisterBlock
    {
        private uint _levels;

        public uint[] Functions { get; } = new uint[60];

        public List<string> Log { get; } = [];

        public override ulong Length => 0xB4;

        public override bool IsGone => false;

        public override uint Read32(ulong offset)
        {
            if (offset == 0x34)
                return _levels;
            Assert.True(offset <= 0x14 && offset % 4 == 0, $"read at 0x{offset:x}");
            var value = 0u;
            for (var i = 0; i < 10; i++)
                value |= Functions[(int)(offset / 4) * 10 + i] << (i * 3);
            return value;
        }

        public override void Write32(ulong offset, uint value)
        {
            switch (offset)
            {
                case <= 0x14:
                    for (var i = 0; i < 10; i++)
                    {
                        var pin = (int)(offset / 4) * 10 + i;
                        var function = value >> (i * 3) & 7;
                        if (Functions[pin] != function)
                            Log.Add($"function of {pin} is {function}");
                        Functions[pin] = function;
                    }

                    break;
                case 0x1C:
                    _levels |= value;
                    Log.Add($"set {value:x}");
                    break;
                case 0x28:
                    _levels &= ~value;
                    Log.Add($"clear {value:x}");
                    break;
                case 0x94:
                    Log.Add($"pull {value}");
                    break;
                case 0x98:
                    Log.Add($"clock {value:x}");
                    break;
                default:
                    Assert.Fail($"write at 0x{offset:x}");
                    break;
            }
        }

        public override byte Read8(ulong offset) => throw new NotSupportedException();

        public override ushort Read16(ulong offset) => throw new NotSupportedException();

        public override ulong Read64(ulong offset) => throw new NotSupportedException();

        public override void Write8(ulong offset, byte value) => throw new NotSupportedException();

        public override void Write16(ulong offset, ushort value) => throw new NotSupportedException();

        public override void Write64(ulong offset, ulong value) => throw new NotSupportedException();
    }
}
