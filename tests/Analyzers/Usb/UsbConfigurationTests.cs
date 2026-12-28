using DotKernel.Drivers.Usb.Xhci;
using DotKernel.Interfaces;
using Xunit;

namespace DotKernel.Tests.Analyzers.Usb;

/// <summary>What a device says of itself (#82), true or not.</summary>
public sealed class UsbConfigurationTests
{
    private static readonly byte[] Keyboard = [9, 4, 0, 0, 1, 3, 1, 1, 0];
    private static readonly byte[] KeyboardClass = [9, 0x21, 0x11, 1, 0, 1, 0x22, 63, 0];
    private static readonly byte[] KeyboardIn = [7, 5, 0x81, 3, 8, 0, 10];

    [Fact]
    public void AnInterfaceHasItsEndpointsAndDescriptors()
    {
        var found = Read(UsbSpeed.Full, Keyboard, KeyboardClass, KeyboardIn)!;
        Assert.Equal(1, found.Value);
        var only = Assert.Single(found.Interfaces);
        Assert.Equal((0, 3, 1, 1), (only.Number, only.Class, only.Subclass, only.Protocol));
        Assert.Equal([.. Keyboard, .. KeyboardClass, .. KeyboardIn], only.Descriptors);
        var endpoint = Assert.Single(only.Endpoints);
        Assert.True(endpoint.IsIn && endpoint.IsInterrupt);
        Assert.Equal((8, 3, 0), (endpoint.PacketBytes, endpoint.ContextIndex, endpoint.Burst));
    }

    [Fact]
    public void OtherSettingsAreLeftOut()
    {
        byte[] other = [9, 4, 0, 1, 1, 3, 0, 0, 0];
        byte[] second = [9, 4, 1, 0, 1, 8, 6, 80, 0];
        byte[] bulk = [7, 5, 2, 2, 64, 0, 0];
        var found = Read(UsbSpeed.Full, Keyboard, KeyboardIn, other, [7, 5, 0x83, 3, 8, 0, 1], second, bulk, Keyboard)!;
        Assert.Equal([0, 1], found.Interfaces.Select(i => (int)i.Number));
        Assert.Equal([.. Keyboard, .. KeyboardIn], found.Interfaces[0].Descriptors);
        Assert.Equal([.. second, .. bulk], found.Interfaces[1].Descriptors);
        Assert.Equal(4, Assert.Single(found.Interfaces[1].Endpoints).ContextIndex);
    }

    [Theory]
    [InlineData(1u, 1, 3)]
    [InlineData(1u, 10, 6)]
    [InlineData(2u, 255, 10)]
    [InlineData(1u, 0, 3)]
    [InlineData(3u, 4, 3)]
    [InlineData(3u, 0, 0)]
    [InlineData(4u, 16, 15)]
    [InlineData(4u, 255, 15)]
    public void AnIntervalBecomesAPowerOfTwo(uint speed, byte said, int expected) =>
        Assert.Equal(expected, UsbEndpoint.Read([7, 5, 0x81, 3, 8, 0, said], (UsbSpeed)speed)!.Interval);

    [Theory]
    [InlineData(1u, 2, 64, true)]
    [InlineData(1u, 2, 512, false)]
    [InlineData(2u, 2, 8, false)]
    [InlineData(2u, 3, 9, false)]
    [InlineData(3u, 2, 512, true)]
    [InlineData(3u, 2, 64, false)]
    [InlineData(4u, 2, 1024, true)]
    [InlineData(4u, 2, 512, false)]
    [InlineData(3u, 3, 0, false)]
    [InlineData(3u, 1, 512, false)]
    [InlineData(3u, 0, 64, false)]
    public void AnEndpointHasToSuitItsSpeed(uint speed, byte type, int packet, bool isRight) =>
        Assert.Equal(isRight, UsbEndpoint.Read([7, 5, 0x81, type, (byte)packet, (byte)(packet >> 8), 1], (UsbSpeed)speed) != null);

    [Fact]
    public void BurstsComeFromWhereTheSpeedSays()
    {
        byte[] bulk = [7, 5, 0x81, 2, 0, 4, 0];
        byte[] companion = [6, 0x30, 15, 0, 0, 0];
        Assert.Equal(15, Read(UsbSpeed.Super, Keyboard, bulk, companion)!.Interfaces[0].Endpoints[0].Burst);
        Assert.Equal(0, Read(UsbSpeed.Super, Keyboard, bulk, [6, 0x30, 16, 0, 0, 0])!.Interfaces[0].Endpoints[0].Burst);
        var twice = UsbEndpoint.Read([7, 5, 0x81, 3, 0, 4 | 1 << 3, 1], UsbSpeed.High)!;
        Assert.Equal((1024, 1), (twice.PacketBytes, twice.Burst));
    }

    [Fact]
    public void OnlyTheFirstOfTwoEqualEndpointsCounts()
    {
        var found = Read(UsbSpeed.Full, Keyboard, KeyboardIn, [7, 5, 0x81, 2, 64, 0, 0], [9, 4, 1, 0, 1, 8, 6, 80, 0], KeyboardIn)!;
        Assert.True(Assert.Single(found.Interfaces[0].Endpoints).IsInterrupt);
        Assert.Empty(found.Interfaces[1].Endpoints);
    }

    public static TheoryData<byte[]> Lies => new()
    {
        { (byte[])[] }, { (byte[])[9, 2, 9, 0, 0, 1, 0, 0x80] }, { (byte[])[9, 4, 9, 0, 0, 1, 0, 0x80, 0] }, { (byte[])[8, 2, 9, 0, 0, 1, 0, 0x80, 0] }, { (byte[])[9, 2, 8, 0, 0, 1, 0, 0x80, 0] },
        { (byte[])[9, 2, 10, 0, 0, 1, 0, 0x80, 0] }, { (byte[])[9, 2, 9, 0, 0, 0, 0, 0x80, 0] }, { (byte[])[9, 2, 10, 0, 0, 1, 0, 0x80, 0, 1] }, { (byte[])[9, 2, 11, 0, 0, 1, 0, 0x80, 0, 0, 4] },
        { (byte[])[9, 2, 11, 0, 0, 1, 0, 0x80, 0, 3, 4] },
    };

    [Theory]
    [MemberData(nameof(Lies))]
    public void LengthsThatDoNotFitAreRefused(byte[] said) => Assert.Null(UsbConfiguration.Read(said, UsbSpeed.Full));

    /// <summary>Whatever a device sends, it is refused, or what comes of it can be handed to the controller.</summary>
    [Fact]
    public void NoLieGetsThrough()
    {
        var random = new Random(82);
        var good = Whole(Keyboard, KeyboardClass, KeyboardIn, [9, 4, 1, 0, 2, 8, 6, 80, 0], [7, 5, 0x82, 2, 0, 2, 0], [6, 0x30, 3, 0, 0, 0], [7, 5, 3, 2, 0, 2, 0]);
        var read = 0;
        for (var i = 0; i < 200_000; i++)
        {
            var said = good.ToArray();
            for (var changes = random.Next(1, 6); changes > 0; changes--)
                said[random.Next(said.Length)] = (byte)random.Next(256);
            var speed = (UsbSpeed)random.Next(1, 6);
            var found = UsbConfiguration.Read(said.AsSpan(0, random.Next(4) == 0 ? random.Next(said.Length) : said.Length), speed);
            if (found == null)
                continue;
            read++;
            Assert.NotEqual(0, found.Value);
            Assert.InRange(found.Interfaces.Count, 0, UsbConfiguration.MaxInterfaces);
            Assert.Distinct(found.Interfaces.Select(each => each.Number));
            var endpoints = found.Interfaces.SelectMany(each => each.Endpoints).ToList();
            Assert.Distinct(endpoints.Select(each => each.ContextIndex));
            Assert.All(endpoints, each =>
            {
                Assert.InRange(each.ContextIndex, 2, 31);
                Assert.InRange(each.PacketBytes, 1, 1024);
                Assert.InRange(each.Burst, 0, 15);
                Assert.InRange(each.Interval, 0, 15);
            });
        }

        Assert.InRange(read, 1_000, 199_000);
    }

    private static UsbConfiguration? Read(UsbSpeed speed, params byte[][] parts) => UsbConfiguration.Read(Whole(parts), speed);

    private static byte[] Whole(params byte[][] parts)
    {
        var total = UsbConfiguration.HeadBytes + parts.Sum(part => part.Length);
        return [9, 2, (byte)total, (byte)(total >> 8), 1, 1, 0, 0x80, 50, .. parts.SelectMany(part => part)];
    }
}
