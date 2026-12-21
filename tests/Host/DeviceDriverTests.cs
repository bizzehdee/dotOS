using DotKernel.Drivers;
using DotKernel.Drivers.BootClock;
using DotKernel.Drivers.BootFramebuffer;
using DotKernel.Drivers.CmosRtc;
using DotKernel.Drivers.Pl011;
using DotKernel.Drivers.Ps2;
using DotKernel.Drivers.Uart16550;
using DotKernel.Interfaces;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The device drivers' hardware logic (#55), against simulated registers: the UARTs' register sequences, the CMOS clock's
/// decoding and its torn-read guard, the date at boot, the framebuffer description's checks and pixel packing, scan code
/// set 2, mouse packets, and the i8042's bring-up and IntelliMouse detection.
/// </summary>
public sealed class DeviceDriverTests
{
    [Fact]
    public void A16550IsSetTo8N1WithFifosAndWaitsForRoomBeforeEachByte()
    {
        var uart = new Recorder { Reads = { [5] = 0x20 } };
        var port = new Uart16550Port(uart, 0);
        port.Initialise(1);
        port.Write((byte)'A');

        Assert.Equal(
            [(1UL, (byte)0), (3, 0x80), (0, 1), (1, 0), (3, 0x03), (2, 0x07), (4, 0x03), (0, (byte)'A')],
            uart.Writes);
    }

    [Fact]
    public void A16550WithItsRateUnknownKeepsTheFirmwaresDivisorAndHonoursRegisterShift()
    {
        var uart = new Recorder { Reads = { [5 << 2] = 0x20 } };
        new Uart16550Port(uart, 2).Initialise(0);

        Assert.DoesNotContain(uart.Writes, write => write.Value == 0x80);
        Assert.All(uart.Writes, write => Assert.Equal(0UL, write.Offset % 4));
    }

    [Fact]
    public void APl011IsDisabledWhileItChangesAndWritesOnlyWithRoomInItsFifo()
    {
        var uart = new Recorder();
        var port = new Pl011Port(uart);
        port.Initialise();
        port.Write((byte)'Z');

        Assert.Equal(0x30UL, uart.Writes[0].Offset);
        Assert.Equal(0u, uart.Writes[0].Value);
        Assert.Contains((0x30UL, 0x101u), uart.Writes);
        Assert.Equal((0UL, (uint)'Z'), uart.Writes[^1]);
    }

    [Theory]
    [InlineData(2026, 12, 21, 0, 0, 0, 1797811200UL)]
    [InlineData(1970, 1, 1, 0, 0, 0, 0UL)]
    [InlineData(2000, 2, 29, 12, 34, 56, 951827696UL)]
    public void CivilTimeCountsSecondsSince1970(uint year, uint month, uint day, uint hour, uint minute, uint second, ulong expected)
    {
        Assert.Equal(expected, CivilTime.ToUnixSeconds(year, month, day, hour, minute, second));
    }

    [Fact]
    public void TheCmosClockDecodesBcdTwelveHourAndBinaryTwentyFourHour()
    {
        // 2026-12-21 3:04:05 PM in BCD, 12-hour (status B 0): hour 0x83 has the afternoon bit.
        Assert.True(CmosClock.Decode(new CmosClock.Raw(0x05, 0x04, 0x83, 0x21, 0x12, 0x26, 0x20), 0x00, out var bcd));
        Assert.Equal(CivilTime.ToUnixSeconds(2026, 12, 21, 15, 4, 5), bcd);
        // The same in binary, 24-hour (status B 0x06).
        Assert.True(CmosClock.Decode(new CmosClock.Raw(5, 4, 15, 21, 12, 26, 20), 0x06, out var binary));
        Assert.Equal(bcd, binary);
        // 12 AM is midnight.
        Assert.True(CmosClock.Decode(new CmosClock.Raw(0, 0, 0x12, 1, 1, 0x26, 0x20), 0x00, out var midnight));
        Assert.Equal(CivilTime.ToUnixSeconds(2026, 1, 1, 0, 0, 0), midnight);
        // 31 February is not a date.
        Assert.False(CmosClock.Decode(new CmosClock.Raw(0, 0, 0, 0x31, 0x02, 0x26, 0x20), 0x02, out _));
    }

    [Fact]
    public void TheCmosClockReadsUntilTwoReadsAgree()
    {
        var cmos = new FakeCmos { Registers = { [0x00] = 0x59, [0x02] = 0x59, [0x04] = 0x23, [0x07] = 0x31, [0x08] = 0x12, [0x09] = 0x26, [0x32] = 0x20, [0x0B] = 0x02 } };
        // The first read is torn by a rollover to 2027-01-01 00:00:00 part way through.
        cmos.OnRead = (index, reads) =>
        {
            if (reads == 3)
            {
                cmos.Registers[0x00] = 0; cmos.Registers[0x02] = 0; cmos.Registers[0x04] = 0;
                cmos.Registers[0x07] = 1; cmos.Registers[0x08] = 1; cmos.Registers[0x09] = 0x27;
            }
        };

        Assert.True(new CmosClock(cmos).TryRead(out var seconds));
        Assert.Equal(CivilTime.ToUnixSeconds(2027, 1, 1, 0, 0, 0), seconds);
    }

    [Fact]
    public void TheCmosClockGivesUpWhileAnUpdateNeverEnds()
    {
        var cmos = new FakeCmos { Registers = { [0x0A] = 0x80 } };
        Assert.False(new CmosClock(cmos).TryRead(out _));
    }

    [Fact]
    public void TheDateAtBootAddsTheTimeSinceBoot()
    {
        var description = new byte[16];
        BitConverter.GetBytes(0x0000_0031_5442_4B44UL).CopyTo(description, 0);
        BitConverter.GetBytes(1_797_811_200L).CopyTo(description, 8);

        Assert.True(BootDate.TryUtcNow(description, 2_500_000_000, out var utc));
        Assert.Equal(1_797_811_202_500_000_000UL, utc);
        description[0] = 0;
        Assert.False(BootDate.TryUtcNow(description, 0, out _));
        Assert.False(BootDate.TryUtcNow(null, 0, out _));
    }

    [Fact]
    public void AFramebufferDescriptionIsCheckedAgainstTheCarvedRegion()
    {
        var description = Framebuffer(0x8000_0000, 1280, 800, 5120, 32);
        Assert.True(FramebufferFormat.TryParse(description, 0x8000_0000, 5120 * 800, out var format, out _));
        Assert.Equal((1280u, 800u, 5120u, 4u), (format!.Width, format.Height, format.Pitch, format.BytesPerPixel));

        Assert.False(FramebufferFormat.TryParse(description, 0x8000_0000, 5120 * 799, out _, out var tooSmall));
        Assert.Contains("carved region", tooSmall);
        Assert.False(FramebufferFormat.TryParse(description, 0x9000_0000, 5120 * 800, out _, out _));
        Assert.False(FramebufferFormat.TryParse(Framebuffer(0x8000_0000, 1280, 800, 1280, 32), 0x8000_0000, 1UL << 30, out _, out var pitch));
        Assert.Contains("pitch", pitch);
        Assert.False(FramebufferFormat.TryParse(Framebuffer(0x8000_0000, 1280, 800, 5120, 8), 0x8000_0000, 1UL << 30, out _, out _));
        Assert.False(FramebufferFormat.TryParse(new byte[12], 0, 0, out _, out _));
    }

    [Fact]
    public void PixelsArePackedByTheDescriptionsMasks()
    {
        Assert.True(FramebufferFormat.TryParse(Framebuffer(0, 4, 4, 16, 32), 0, 64, out var xrgb, out _));
        Assert.Equal(0x00FF8001u, xrgb!.Pack(0xFF8001));
        // RGB 5:6:5.
        Assert.True(FramebufferFormat.TryParse(Framebuffer(0, 4, 4, 8, 16, 5, 11, 6, 5, 5, 0), 0, 32, out var rgb565, out _));
        Assert.Equal(0xF800u, rgb565!.Pack(0xFF0000));
        Assert.Equal(0x07E0u, rgb565.Pack(0x00FF00));
        Assert.Equal(0x001Fu, rgb565.Pack(0x0000FF));
    }

    [Fact]
    public void FillsAndRowsAreClippedToTheScreen()
    {
        Assert.True(FramebufferFormat.TryParse(Framebuffer(0, 4, 3, 16, 32), 0, 48, out var format, out _));
        var memory = new Recorder();
        var painter = new FramebufferPainter(memory, format!);

        painter.Fill(2, 1, 100, 100, 0x123456);
        Assert.Equal([(24UL, 0x123456u), (28, 0x123456), (40, 0x123456), (44, 0x123456)], memory.Writes);

        memory.Writes.Clear();
        painter.WriteRow(3, 0, [1, 2, 3, 4, 5, 6]);
        Assert.Equal([(12UL, 0x010203u)], memory.Writes);
        memory.Writes.Clear();
        painter.Fill(4, 0, 1, 1, 0);
        Assert.Empty(memory.Writes);
    }

    [Fact]
    public void ScanCodeSet2GivesPressesReleasesAndExtendedKeys()
    {
        var decoder = new ScanCodeSet2();
        var keys = new List<(KeyCode, bool)>();
        foreach (var value in new byte[] { 0x1C, 0xF0, 0x1C, 0xE0, 0x75, 0xE0, 0xF0, 0x75, 0x12, 0xF0, 0x12, 0x5A })
        {
            if (decoder.Feed(value, out var code, out var down))
                keys.Add((code, down));
        }

        Assert.Equal(
            [(KeyCode.A, true), (KeyCode.A, false), (KeyCode.Up, true), (KeyCode.Up, false), (KeyCode.LeftShift, true), (KeyCode.LeftShift, false), (KeyCode.Enter, true)],
            keys);
    }

    [Fact]
    public void PauseAndPrintScreensFakeShiftsAreSwallowed()
    {
        var decoder = new ScanCodeSet2();
        var keys = new List<KeyCode>();
        foreach (var value in new byte[] { 0xE1, 0x14, 0x77, 0xE1, 0xF0, 0x14, 0xF0, 0x77, 0xE0, 0x12, 0xE0, 0x7C, 0x1C })
        {
            if (decoder.Feed(value, out var code, out _))
                keys.Add(code);
        }

        Assert.Equal([KeyCode.A], keys);
    }

    [Fact]
    public void MousePacketsGiveScreenMotionButtonsAndWheel()
    {
        var plain = new MousePackets(0);
        Assert.False(plain.Feed(0x09, out _, out _, out _, out _));
        Assert.False(plain.Feed(10, out _, out _, out _, out _));
        // Left button, x +10, y +5 on the mouse (up), so -5 on the screen.
        Assert.True(plain.Feed(5, out var dx, out var dy, out var wheel, out var buttons));
        Assert.Equal((10, -5, 0, (byte)1), (dx, dy, wheel, buttons));

        var fiveButtons = new MousePackets(4);
        // x -1 (sign bit), y -2 (down on the mouse, so +2 on the screen), wheel +1 (down), button 4.
        foreach (var value in new byte[] { 0x38, 0xFF, 0xFE })
            Assert.False(fiveButtons.Feed(value, out _, out _, out _, out _));
        Assert.True(fiveButtons.Feed(0x11, out dx, out dy, out wheel, out buttons));
        Assert.Equal((-1, 2, 1, (byte)0x08), (dx, dy, wheel, buttons));
    }

    [Fact]
    public void AMousePacketOutOfStepIsDroppedUntilAFirstByteComes()
    {
        var mouse = new MousePackets(3);
        Assert.False(mouse.Feed(0x05, out _, out _, out _, out _));      // bit 3 clear: not a first byte
        foreach (var value in new byte[] { 0x08, 1, 1 })
            Assert.False(mouse.Feed(value, out _, out _, out _, out _));
        Assert.True(mouse.Feed(0x0F, out _, out _, out var wheel, out _));
        Assert.Equal(-1, wheel);
    }

    [Fact]
    public void TheI8042IsBroughtUpWithTranslationOffAndAWheelMouseDetected()
    {
        var controller = new FakeI8042 { MouseId = 3 };
        var i8042 = new I8042(controller.Data, controller.Control, () => { });

        Assert.True(i8042.Initialise(out var problem), problem);
        Assert.True(i8042.HasSecondPort && i8042.KeyboardReady && i8042.MouseReady);
        Assert.Equal(3, i8042.MouseId);
        Assert.Equal(0, controller.Configuration & 0x43);         // interrupts and translation off until asked
        Assert.Contains((byte)0x02, controller.KeyboardBytes);    // scan code set 2

        i8042.EnableInterrupts();
        Assert.Equal(0x03, controller.Configuration & 0x43);
    }

    [Fact]
    public void AnI8042ThatFailsItsSelfTestIsRefused()
    {
        var controller = new FakeI8042 { SelfTestResult = 0xFC };
        Assert.False(new I8042(controller.Data, controller.Control, () => { }).Initialise(out var problem));
        Assert.Contains("self-test", problem);
    }

    private static byte[] Framebuffer(ulong physical, ulong width, ulong height, ulong pitch, ushort bits,
        byte redSize = 8, byte redShift = 16, byte greenSize = 8, byte greenShift = 8, byte blueSize = 8, byte blueShift = 0)
    {
        var bytes = new byte[56];
        BitConverter.GetBytes(0x0000_0031_4246_4B44UL).CopyTo(bytes, 0);
        BitConverter.GetBytes(physical).CopyTo(bytes, 8);
        BitConverter.GetBytes(width).CopyTo(bytes, 16);
        BitConverter.GetBytes(height).CopyTo(bytes, 24);
        BitConverter.GetBytes(pitch).CopyTo(bytes, 32);
        BitConverter.GetBytes(bits).CopyTo(bytes, 40);
        bytes[42] = 1;
        (bytes[43], bytes[44], bytes[45], bytes[46], bytes[47], bytes[48]) = (redSize, redShift, greenSize, greenShift, blueSize, blueShift);
        return bytes;
    }

    // Records every write as (offset, value); reads come from Reads, 0 otherwise.
    private sealed class Recorder : RegisterBlock
    {
        public List<(ulong Offset, uint Value)> Writes { get; } = [];

        public Dictionary<ulong, uint> Reads { get; } = [];

        public override ulong Length => ulong.MaxValue;

        public override bool IsGone => false;

        public override byte Read8(ulong offset) => (byte)Reads.GetValueOrDefault(offset);

        public override ushort Read16(ulong offset) => (ushort)Reads.GetValueOrDefault(offset);

        public override uint Read32(ulong offset) => Reads.GetValueOrDefault(offset);

        public override ulong Read64(ulong offset) => Reads.GetValueOrDefault(offset);

        public override void Write8(ulong offset, byte value) => Writes.Add((offset, value));

        public override void Write16(ulong offset, ushort value) => Writes.Add((offset, value));

        public override void Write32(ulong offset, uint value) => Writes.Add((offset, value));

        public override void Write64(ulong offset, ulong value) => Writes.Add((offset, (uint)value));
    }

    // The CMOS's index port (offset 0) and data port (offset 1).
    private sealed class FakeCmos : RegisterBlock
    {
        private byte _index;
        private int _reads;

        public byte[] Registers { get; } = new byte[128];

        public Action<byte, int>? OnRead { get; set; }

        public override ulong Length => 2;

        public override bool IsGone => false;

        public override byte Read8(ulong offset)
        {
            if (offset != 1)
                return 0;
            OnRead?.Invoke(_index, ++_reads);
            return Registers[_index];
        }

        public override void Write8(ulong offset, byte value)
        {
            if (offset == 0)
                _index = (byte)(value & 0x7F);
        }

        public override ushort Read16(ulong offset) => throw new NotSupportedException();

        public override uint Read32(ulong offset) => throw new NotSupportedException();

        public override ulong Read64(ulong offset) => throw new NotSupportedException();

        public override void Write16(ulong offset, ushort value) => throw new NotSupportedException();

        public override void Write32(ulong offset, uint value) => throw new NotSupportedException();

        public override void Write64(ulong offset, ulong value) => throw new NotSupportedException();
    }

    // An i8042 with a keyboard on port 1 and a mouse on port 2 that answers the IntelliMouse knocks with MouseId.
    private sealed class FakeI8042
    {
        private readonly Queue<(byte Value, bool FromMouse)> _output = new();
        private byte _pendingCommand;
        private bool _toMouse;
        private readonly List<byte> _rates = [];
        private bool _secondEnabled;

        public FakeI8042()
        {
            Data = new Port(this, data: true);
            Control = new Port(this, data: false);
        }

        public RegisterBlock Data { get; }

        public RegisterBlock Control { get; }

        public byte Configuration { get; private set; } = 0x47;

        public byte SelfTestResult { get; set; } = 0x55;

        public byte MouseId { get; set; }

        public List<byte> KeyboardBytes { get; } = [];

        private byte Status => (byte)((_output.Count > 0 ? 0x01 : 0) | (_output.Count > 0 && _output.Peek().FromMouse ? 0x20 : 0));

        private void Command(byte value)
        {
            switch (value)
            {
                case 0x20: Reply((byte)(Configuration & ~(_secondEnabled ? 0x20 : 0))); break;
                case 0x60: case 0xD4: _pendingCommand = value; break;
                case 0xA7: _secondEnabled = false; break;
                case 0xA8: _secondEnabled = true; break;
                case 0xAA: Reply(SelfTestResult); break;
                case 0xA9: case 0xAB: Reply(0x00); break;
            }
        }

        private void WriteData(byte value)
        {
            var command = _pendingCommand;
            _pendingCommand = 0;
            if (command == 0x60)
            {
                Configuration = value;
                return;
            }

            if (command == 0xD4)
            {
                Mouse(value);
                return;
            }

            KeyboardBytes.Add(value);
            Reply(0xFA);
            if (value == 0xFF)
                Reply(0xAA);
        }

        private void Mouse(byte value)
        {
            if (_toMouse)
            {
                _toMouse = false;
                _rates.Add(value);
                Reply(0xFA, true);
                return;
            }

            Reply(0xFA, true);
            switch (value)
            {
                case 0xFF: Reply(0xAA, true); Reply(0x00, true); _rates.Clear(); break;
                case 0xF3: _toMouse = true; break;
                case 0xF2: Reply(Detected(), true); break;
            }
        }

        private byte Detected()
        {
            var last = _rates.Count >= 3 ? _rates.GetRange(_rates.Count - 3, 3) : [];
            if (last.SequenceEqual(new byte[] { 200, 100, 80 }) && MouseId >= 3)
                return 3;
            return last.SequenceEqual(new byte[] { 200, 200, 80 }) && MouseId == 4 ? (byte)4 : (byte)(MouseId >= 3 ? 3 : 0);
        }

        private void Reply(byte value, bool fromMouse = false) => _output.Enqueue((value, fromMouse));

        private sealed class Port(FakeI8042 controller, bool data) : RegisterBlock
        {
            public override ulong Length => 1;

            public override bool IsGone => false;

            public override byte Read8(ulong offset) => data ? (controller._output.Count > 0 ? controller._output.Dequeue().Value : (byte)0) : controller.Status;

            public override void Write8(ulong offset, byte value)
            {
                if (data)
                    controller.WriteData(value);
                else
                    controller.Command(value);
            }

            public override ushort Read16(ulong offset) => throw new NotSupportedException();

            public override uint Read32(ulong offset) => throw new NotSupportedException();

            public override ulong Read64(ulong offset) => throw new NotSupportedException();

            public override void Write16(ulong offset, ushort value) => throw new NotSupportedException();

            public override void Write32(ulong offset, uint value) => throw new NotSupportedException();

            public override void Write64(ulong offset, ulong value) => throw new NotSupportedException();
        }
    }
}
