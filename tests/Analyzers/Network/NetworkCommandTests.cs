using System.Net;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;
using DotOS.Ipc;
using DotOS.NetworkSubsystem;
using DotOS.ShellSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers.Network;

/// <summary>The shell's <c>net</c> and <c>ping</c> (#88), and addresses as text, against .NET's own.</summary>
public sealed class NetworkCommandTests
{
    private readonly List<string> _lines = [];
    private readonly FakeNetwork _network = new();

    [Theory]
    [InlineData("0.0.0.0", "0.0.0.0")]
    [InlineData("192.0.2.1", "192.0.2.1")]
    [InlineData("255.255.255.255", "255.255.255.255")]
    [InlineData("::", "::")]
    [InlineData("::1", "::1")]
    [InlineData("1::", "1::")]
    [InlineData("2001:DB8:0:0:1:0:0:1", "2001:db8::1:0:0:1")]
    [InlineData("2001:db8:0:1:1:1:1:1", "2001:db8:0:1:1:1:1:1")]
    [InlineData("0:0:1:0:0:0:1:0", "0:0:1::1:0")]
    [InlineData("64:ff9b::192.0.2.33", "64:ff9b::c000:221")]
    [InlineData("::ffff:192.0.2.1", "192.0.2.1")]
    [InlineData("1:2:3:4:5:6:7::", "1:2:3:4:5:6:7:0")]
    public void AddressesAreReadAndWritten(string text, string written)
    {
        Assert.True(AddressText.TryRead(text, out var high, out var low));
        Assert.Equal(written, AddressText.Write(high, low));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData(":")]
    [InlineData(":::")]
    [InlineData("1.2.3")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.2.3.256")]
    [InlineData("1.2.3.04")]
    [InlineData("1.2.3.4 ")]
    [InlineData("1:2:3:4:5:6:7")]
    [InlineData("1:2:3:4:5:6:7:8:9")]
    [InlineData("1:2:3:4:5:6:7:8::")]
    [InlineData("1::2::3")]
    [InlineData("1:2:3:4:5:6:7:")]
    [InlineData(":1:2:3:4:5:6:7")]
    [InlineData("12345::")]
    [InlineData("g::")]
    [InlineData("1:2:3:4:5:6:7:1.2.3.4")]
    [InlineData("::1.2.3.4:1")]
    [InlineData("fe80::1%1")]
    [InlineData("example")]
    public void WhatIsNoAddressIsRefused(string text) => Assert.False(AddressText.TryRead(text, out _, out _));

    [Fact]
    public void AnyAddressComesBackAndIsWhatDotNetReads()
    {
        var random = new Random(1);
        for (var i = 0; i < 100_000; i++)
        {
            var bytes = new byte[16];
            random.NextBytes(bytes);
            // Many zeros, or the gap would never be there.
            for (var group = 0; group < 8; group++)
            {
                if (random.Next(2) == 0)
                    bytes[2 * group] = bytes[(2 * group) + 1] = 0;
            }

            var address = StackBench.Ip(new IPAddress(bytes).ToString());
            var text = AddressText.Write(address.High, address.Low);
            Assert.Equal(new IPAddress(bytes), IPAddress.Parse(text).MapToIPv6());
            Assert.True(AddressText.TryRead(text, out var high, out var low));
            Assert.Equal((address.High, address.Low), (high, low));
        }
    }

    [Fact]
    public void NetShowsInterfacesAddressesAndWaysOut()
    {
        Commands().Run(["net"]);
        Assert.Equal(
        [
            "loopback up, MTU 65535",
            "  127.0.0.1/8",
            "virtio-net.0 up, 52:54:00:12:34:56, MTU 1500",
            "  10.0.2.15/24",
            "  fd00::1/64",
            "usb-net.0 down, 52:54:00:12:34:58, MTU 1500",
            "everything else of IPv4 through 10.0.2.2 on virtio-net.0",
            "everything else of IPv6 through fe80::2 on virtio-net.0",
            "names from 10.0.2.3",
            "names from fd00::3",
            "the time from 10.0.2.4",
        ], _lines);
        _lines.Clear();
        _network.Answer = Status.PeerDied;
        Commands().Run(["net"]);
        Assert.Equal(["net failed: status 9"], _lines);
    }

    [Fact]
    public void PingSaysWhatCameOfEach()
    {
        _network.Results = new([(PingResult.Answered, 1_234_567), (PingResult.TimedOut, 0), (PingResult.Unreachable, 0), (PingResult.Answered, 50_000)]);
        Ping("10.0.2.2");
        Assert.Equal(
        [
            "answer from 10.0.2.2 after 1.23 ms", "no answer in 2 s", "somebody on the way says that it cannot be reached", "answer from 10.0.2.2 after 0.05 ms", "2 of 4 answered",
        ], _lines);
        Assert.Equal(StackBench.Ip("10.0.2.2"), _network.Asked);
    }

    [Fact]
    public void PingSaysWhyItCannot()
    {
        _network.Answer = Status.NotFound;
        Ping("2001:db8::1");
        _network.Answer = Status.PeerDied;
        Ping("2001:db8::1");
        Ping("example");
        new NetworkCommands(null, new PermissionCommands(new AppRights(null, null, _ => null), _lines.Add), null, _lines.Add).Ping(["ping", "::1"]);
        Assert.Equal(["there is no way to 2001:db8::1", "ping failed: status 9"], _lines[..2]);
        Assert.Equal("the search for the name failed: status 9", _lines[2]);
        Assert.Equal("this system has no Network subsystem", _lines[3]);
    }

    [Fact]
    public void PingFindsTheAddressOfAName()
    {
        _network.Results = new(Enumerable.Repeat((PingResult.Answered, 1_000_000UL), 4));
        _network.Found = [.. IPAddress.Parse("2001:db8::7").GetAddressBytes(), .. IPAddress.Parse("::ffff:10.0.2.2").GetAddressBytes()];
        Ping("example");
        Assert.Equal(("example is 2001:db8::7", "4 of 4 answered"), (_lines[0], _lines[^1]));
        Assert.Equal(StackBench.Ip("2001:db8::7"), _network.Asked);
        _lines.Clear();
        _network.Found = [];
        foreach (var result in new[] { LookupResult.NoAddress, LookupResult.NoAnswer, LookupResult.NoServer })
        {
            _network.Lookup = result;
            Ping("example");
        }

        _network.Answer = Status.InvalidArgument;
        Ping("a b");
        Assert.Equal(["example has no address", "no server for names has answered", "no network has named a server for names", "a b is neither a name nor an address"], _lines);
    }

    private NetworkCommands Commands() => new(_network, new PermissionCommands(new AppRights(null, null, _ => null), _lines.Add), null, _lines.Add);

    private void Ping(string address) => Commands().Ping(["ping", address]);

    private sealed class FakeNetwork : INetwork
    {
        private readonly (string Name, bool IsUp, ulong Hardware, uint Mtu, (string, uint)[] Addresses)[] _interfaces =
        [
            ("loopback", true, 0, 65535, [("127.0.0.1", 8)]),
            ("virtio-net.0", true, 0x563412005452, 1500, [("10.0.2.15", 24), ("fd00::1", 64)]),
            ("usb-net.0", false, 0x583412005452, 1500, []),
        ];

        public Status Answer { get; set; }

        public Queue<(PingResult Result, ulong Nanoseconds)> Results { get; set; } = [];

        internal IpAddress Asked { get; private set; }

        public LookupResult Lookup { get; set; }

        public byte[] Found { get; set; } = [];

        public Status NextInterface(ulong after, out ulong number, out string name, out bool isUp, out ulong hardwareAddress, out uint mtu)
        {
            (number, name, isUp, hardwareAddress, mtu) = (0, "", false, 0, 0);
            if (Answer != Status.Ok || after == (ulong)_interfaces.Length)
                return Answer != Status.Ok ? Answer : Status.NotFound;
            (name, isUp, hardwareAddress, mtu, _) = _interfaces[after];
            number = after + 1;
            return Status.Ok;
        }

        public Status AddressAt(ulong networkInterface, uint index, out ulong high, out ulong low, out uint prefixLength)
        {
            high = low = prefixLength = 0;
            var addresses = _interfaces[networkInterface - 1].Addresses;
            if (index >= addresses.Length)
                return Status.NotFound;
            var address = StackBench.Ip(addresses[index].Item1);
            (high, low, prefixLength) = (address.High, address.Low, addresses[index].Item2);
            return Status.Ok;
        }

        public Status RouteAt(uint index, out ulong networkInterface, out ulong high, out ulong low, out uint prefixLength, out ulong gatewayHigh, out ulong gatewayLow)
        {
            (string To, string Through, uint Length)[] routes = [("10.0.2.0", "0.0.0.0", 24), ("0.0.0.0", "10.0.2.2", 0), ("fd00::", "::", 64), ("::", "fe80::2", 0)];
            (networkInterface, high, low, prefixLength, gatewayHigh, gatewayLow) = (2, 0, 0, 0, 0, 0);
            if (Answer != Status.Ok || index >= routes.Length)
                return Status.NotFound;
            var (to, through) = (StackBench.Ip(routes[index].To), StackBench.Ip(routes[index].Through));
            (high, low, prefixLength, gatewayHigh, gatewayLow) = (to.High, to.Low, routes[index].Length, through.High, through.Low);
            return Status.Ok;
        }

        public Status BeginPing(ulong high, ulong low, uint milliseconds, Notification done, out ulong ping)
        {
            Asked = new IpAddress(high, low);
            ping = 1;
            return Answer;
        }

        public Status EndPing(ulong ping, out PingResult result, out ulong nanoseconds)
        {
            (result, nanoseconds) = Results.Dequeue();
            return Status.Ok;
        }

        public Status ServerAt(ServerKind kind, uint index, out ulong networkInterface, out ulong high, out ulong low)
        {
            string[] servers = kind == ServerKind.Names ? ["10.0.2.3", "fd00::3"] : ["10.0.2.4"];
            networkInterface = 2;
            var address = index < servers.Length ? StackBench.Ip(servers[index]) : default;
            (high, low) = (address.High, address.Low);
            return Answer != Status.Ok ? Answer : index < servers.Length ? Status.Ok : Status.NotFound;
        }

        public Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup)
        {
            lookup = 1;
            done.Signal(INetwork.SignalBit);
            return Answer;
        }

        public Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses)
        {
            (result, addresses) = (Lookup, Found);
            return Status.Ok;
        }

        public Status OpenForApp(ulong app, AppAccess access, ReadOnlySpan<byte> ports, Notification life, out Endpoint session) => throw new NotSupportedException();

        public Status EndApp(ulong app) => throw new NotSupportedException();

        public Status Watch(Notification changed) => throw new NotSupportedException();

        public Status OpenUdp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint socket, out ushort ownPort) => throw new NotSupportedException();

        public Status OpenTcp(ulong high, ulong low, ushort port, Notification changed, out Endpoint socket) => throw new NotSupportedException();

        public Status ListenTcp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint listener, out ushort ownPort) => throw new NotSupportedException();
    }
}
