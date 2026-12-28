using DotKernel.Drivers.Usb.Hid;
using Xunit;
using static DotKernel.Tests.Analyzers.Usb.HidSamples;

namespace DotKernel.Tests.Analyzers.Usb;

/// <summary>Report descriptors and reports (#83), without a device.</summary>
public sealed class HidReportTests
{
    [Fact]
    public void KeysGoDownAndUp()
    {
        var keyboard = new Reader(Keyboard);
        Assert.Equal((true, false, false, 8), (keyboard.Layout.HasKeys, keyboard.Layout.HasPointer, keyboard.Layout.HasIds, keyboard.Layout.MaxBytes));
        Assert.Equal(["+A"], keyboard.Take("00 00 04 00 00 00 00 00"));
        Assert.Equal([], keyboard.Take("00 00 04 00 00 00 00 00"));
        // In another place, with one more.
        Assert.Equal(["+B"], keyboard.Take("00 00 05 04 00 00 00 00"));
        Assert.Equal(["-A", "-B", "+LeftShift", "+RightAlt", "+C"], keyboard.Take("42 00 06 00 00 00 00 00"));
        Assert.Equal(["-C", "-LeftShift", "-RightAlt"], keyboard.Take("00 00 00 00 00 00 00 00"));
    }

    [Fact]
    public void WithTooManyKeysTheLastOnesStay()
    {
        var keyboard = new Reader(Keyboard);
        keyboard.Take("00 00 04 05 00 00 00 00");
        Assert.Equal(["+LeftControl"], keyboard.Take("01 00 01 01 01 01 01 01"));
        Assert.Equal(["-B", "-LeftControl"], keyboard.Take("00 00 04 00 00 00 00 00"));
    }

    [Fact]
    public void AMouseMovesAndScrolls()
    {
        var mouse = new Reader(Mouse);
        Assert.Equal(["move 5 -3"], mouse.Take("00 05 FD 00"));
        Assert.Equal(["+button 0", "+button 2"], mouse.Take("05 00 00 00"));
        // Forward is 1 for the mouse, and -1 for Input.
        Assert.Equal(["move -127 127", "wheel 0 -1", "-button 0", "-button 2"], mouse.Take("00 81 7F 01"));
        Assert.Equal(["wheel 0 2"], mouse.Take("00 00 00 FE"));
        // -128 is outside its range, and so nothing.
        Assert.Equal([], mouse.Take("00 80 80 80"));
    }

    [Fact]
    public void EachReportOfADeviceIsReadByItself()
    {
        var device = new Reader(GamingMouse);
        Assert.Equal((true, true, true, 20), (device.Layout.HasKeys, device.Layout.HasPointer, device.Layout.HasIds, device.Layout.MaxBytes));
        Assert.Equal(["move 300 -32767", "wheel 3 1", "+button 3"], device.Take("01 08 2C 01 01 80 FF 03"));
        // The buttons that Input does not know are left out, and a key does not let the button go.
        Assert.Equal(["+LeftShift", "+A", "+Z"], device.Take("02 02 10 00 00 20 00 00 00 00 00 00 00 00 00"));
        Assert.Equal(["-button 3"], device.Take("01 E0 00 00 00 00 00 00"));
        Assert.Equal([], device.Take("03 E9 00"));
        Assert.Equal([], device.Take("04" + string.Concat(Enumerable.Repeat(" FF", 19))));
        Assert.Equal([], device.Take("09 FF FF FF FF FF FF FF FF"));
        device.Decoder.Release();
        Assert.Equal(["-A", "-Z", "-LeftShift"], device.Input.Take());
    }

    [Fact]
    public void APositionIsScaled()
    {
        Assert.Equal(["at 32767 100", "+button 0"], new Reader(Tablet).Take("01 FF 7F 64 00 00"));
        // From 100 to 1100.
        var other = new Reader(Bytes("05 01 09 02 A1 01 09 30 09 31 15 64 26 4C 04 75 10 95 02 81 02 C0"));
        Assert.Equal(["at 16383 0"], other.Take("58 02 64 00"));
        Assert.Equal([], other.Take("00 00 64 00"));
    }

    [Fact]
    public void AGamepadIsNoPointer()
    {
        var layout = HidLayout.Read(Gamepad)!;
        Assert.Equal((false, false, 0), (layout.HasKeys, layout.HasPointer, layout.Fields.Count));
    }

    [Fact]
    public void TheBootLayoutsAreReadToo()
    {
        var keyboard = new Reader(HidLayout.BootKeyboard);
        Assert.Equal(["+LeftGui", "+Enter"], keyboard.Take("08 00 28 00 00 00 00 00"));
        var mouse = new Reader(HidLayout.BootMouse);
        Assert.Equal((3, 8), (mouse.Layout.MaxBytes, keyboard.Layout.MaxBytes));
        // What a device adds is its own affair.
        Assert.Equal(["move 1 -1", "+button 1"], mouse.Take("02 01 FF 55"));
        Assert.Equal([], mouse.Take("00 01"));
    }

    /// <summary>The usage before its page, one that brings its own, the first of several names, and a state that is saved.</summary>
    [Theory]
    [InlineData("09 02 05 01 A1 01 09 30 09 31 15 81 25 7F 75 08 95 02 81 06 C0")]
    [InlineData("0B 02 00 01 00 A1 01 05 07 0B 30 00 01 00 0B 31 00 01 00 15 81 25 7F 75 08 95 02 81 06 C0")]
    [InlineData("05 01 09 02 A1 01 A9 01 09 30 09 38 A9 00 09 31 15 81 25 7F 75 08 95 02 81 06 C0")]
    [InlineData("05 01 09 02 15 81 25 7F 75 08 95 02 A4 05 09 25 01 95 10 B4 A1 01 09 30 09 31 81 06 C0")]
    [InlineData("05 01 09 02 A1 01 FE 03 77 01 02 03 19 30 29 31 15 81 25 7F 75 08 95 02 81 06 C0")]
    public void OtherWaysToSayTheSameAreUnderstood(string descriptor) => Assert.Equal(["move 1 2"], new Reader(Bytes(descriptor)).Take("01 02"));

    public static TheoryData<string> Broken =>
    [
        "05",                                                   // cut off
        "05 01 09 02 A1 01 27 FF FF",
        "FE", "FE 05 00 01",
        "C0",                                                   // what was never begun
        "05 01 09 02 A1 01",                                    // or never ended
        "B4",
        "85 00", "86 00 01",                                    // ids that cannot be
        "05 01 09 02 A1 01 09 30 75 08 95 01 81 06 85 01 C0",   // only some reports have one
        "75 08 96 01 04 81 01",                                 // 1025 bytes
        "77 FF FF FF FF 97 FF FF FF FF 81 02",
        "75 00 97 FF FF FF FF 81 02",
    ];

    [Theory]
    [MemberData(nameof(Broken))]
    public void ABrokenDescriptorIsNotUsed(string descriptor) => Assert.Null(HidLayout.Read(Bytes(descriptor)));

    [Fact]
    public void ThereAreLimits()
    {
        Assert.Null(HidLayout.Read(new byte[HidLayout.MaxDescriptorBytes + 1]));
        Assert.Null(HidLayout.Read([.. Enumerable.Repeat((byte)0xA4, 17)]));
        Assert.Null(HidLayout.Read([.. Enumerable.Range(0, 33).SelectMany(_ => new byte[] { 0xA1, 0 }), .. Enumerable.Repeat((byte)0xC0, 33)]));
        byte[] key = [0x09, 4, 0x81, 2];
        byte[] Keys(int count) => [.. Bytes("05 01 09 06 A1 01 05 07 15 00 25 01 75 01 95 01"), .. Enumerable.Range(0, count).SelectMany(_ => key), 0xC0];
        Assert.Equal(256, HidLayout.Read(Keys(256))!.Fields.Count);
        Assert.Null(HidLayout.Read(Keys(257)));
    }

    /// <summary>Whatever a device says, nothing breaks, and nothing stays held.</summary>
    [Fact]
    public void NonsenseDoesNoHarm()
    {
        var random = new Random(83);
        byte[][] real = [Keyboard, Mouse, GamingMouse, Tablet, Gamepad];
        var read = 0;
        for (var i = 0; i < 40_000; i++)
        {
            byte[] descriptor;
            if (i % 4 == 0)
            {
                descriptor = new byte[random.Next(64)];
                random.NextBytes(descriptor);
            }
            else
            {
                descriptor = [.. real[random.Next(real.Length)]];
                for (var changes = random.Next(1, 5); changes > 0; changes--)
                    descriptor[random.Next(descriptor.Length)] = (byte)random.Next(256);
            }

            if (HidLayout.Read(descriptor) is not { } layout)
                continue;
            read++;
            Assert.InRange(layout.MaxBytes, 0, HidLayout.MaxReportBytes);
            var input = new NotedInput();
            var decoder = new HidDecoder(layout, input);
            var held = new HashSet<string>();
            for (var reports = 0; reports < 4; reports++)
            {
                var report = new byte[random.Next(layout.MaxBytes + 2)];
                random.NextBytes(report);
                decoder.Take(report);
            }

            decoder.Release();
            foreach (var each in input.Take())
            {
                if (each[0] == '+')
                    Assert.True(held.Add(each[1..]));
                else if (each[0] == '-')
                    Assert.True(held.Remove(each[1..]));
            }

            Assert.Empty(held);
        }

        Assert.True(read > 5_000, $"only {read} were read");
    }

    private sealed class Reader
    {
        public Reader(byte[] descriptor)
            : this(HidLayout.Read(descriptor)!)
        {
        }

        public Reader(HidLayout layout)
        {
            Assert.NotNull(layout);
            (Layout, Decoder) = (layout, new HidDecoder(layout, Input));
        }

        public HidLayout Layout { get; }

        public HidDecoder Decoder { get; }

        public NotedInput Input { get; } = new();

        public string[] Take(string report)
        {
            Decoder.Take(Bytes(report));
            return Input.Take();
        }
    }
}
