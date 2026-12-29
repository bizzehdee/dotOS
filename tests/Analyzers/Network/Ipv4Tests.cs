using DotKernel.Interfaces;
using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>IPv4, its fragments, ICMP and the loopback interface (#88).</summary>
public sealed class Ipv4Tests
{
    private const string Own = StackBench.Own;
    private const string Peer = StackBench.Peer;
    private const ulong Second = StackBench.Second;
    private const byte TestProtocol = 253;                  // for experiments, RFC 3692

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(56)]
    [InlineData(1472)]
    public void AnEchoIsAnswered(int length)
    {
        var bench = new StackBench();
        AskForEcho(bench, Frames.Bytes(length), out var answer);
        Assert.Equal(Frames.Icmp(0, 0, [0x12, 0x34, 0, 1, .. Frames.Bytes(length)]), answer);
        Assert.Equal(0, bench.Lost);
    }

    [Theory]
    [InlineData("192.0.2.255")]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("192.0.2.11")]
    [InlineData("127.0.0.1")]
    public void AnEchoForAnotherAddressIsNotAnswered(string destination)
    {
        var bench = Acquainted();
        var echo = Frames.Ipv4(Peer, destination, 1, Frames.Icmp(8, 0, [0, 1, 0, 1]));
        bench.Receive(Frames.FromPeer(echo));
        bench.Receive(Frames.FromPeer(echo, Frames.Everybody));
        Assert.Empty(bench.Sent());
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("255.255.255.255")]
    [InlineData("192.0.2.255")]
    [InlineData("224.0.0.1")]
    [InlineData("240.0.0.1")]
    [InlineData(Own)]
    public void AMadeUpSourceIsDropped(string source)
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        bench.Receive(Frames.FromPeer(Frames.Ipv4(source, Own, TestProtocol, [1, 2, 3])));
        Assert.Empty(seen.Received);
        Assert.Empty(bench.Sent());
    }

    [Fact]
    public void AFrameForEverybodyHasNoPacketForOne()
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, TestProtocol, [1]), Frames.Everybody));
        Assert.Empty(seen.Received);
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, "192.0.2.255", TestProtocol, [1]), Frames.Everybody));
        Assert.Single(seen.Received);
    }

    [Fact]
    public void PaddingIsLeftOutAndOptionsAreSkipped()
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        bench.Receive([.. Frames.FromPeer(Frames.Ipv4(Peer, Own, TestProtocol, [1, 2, 3], options: [7, 7, 4, 0, 0, 0, 0, 0])), 9, 9, 9]);
        Assert.Equal([1, 2, 3], Assert.Single(seen.Received));
    }

    [Theory]
    [InlineData(new byte[] { 131, 7, 4, 1, 2, 3, 4, 0 })]
    [InlineData(new byte[] { 1, 137, 7, 4, 1, 2, 3, 4 })]
    [InlineData(new byte[] { 7, 0, 0, 0 })]
    [InlineData(new byte[] { 1, 1, 1, 7 })]
    public void ASourceRouteOrBrokenOptionsAreDropped(byte[] options)
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, TestProtocol, [1], options: options)));
        Assert.Empty(seen.Received);
    }

    [Fact]
    public void AnUnknownProtocolIsRefused()
    {
        var bench = Acquainted();
        var packet = Frames.Ipv4(Peer, Own, TestProtocol, Frames.Bytes(1000));
        bench.Receive(Frames.FromPeer(packet));
        var error = Frames.DataOf(Assert.Single(bench.Sent()), out _, out var to, out _);
        Assert.Equal(Peer, to);
        Assert.Equal(Frames.Icmp(3, 2, [0, 0, 0, 0, .. packet[..548]]), error);
    }

    [Fact]
    public void ErrorsAreLimited()
    {
        var bench = Acquainted();
        for (var i = 0; i < 1000; i++)
            bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, TestProtocol, [1])));
        Assert.InRange(bench.Sent().Length, 50, 99);
        bench.Pass(Second);
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, TestProtocol, [1])));
        Assert.Contains(bench.Sent(), frame => Frames.TypeOf(frame) == 0x0800);
    }

    [Theory]
    [InlineData(new[] { 0, 1, 2 })]
    [InlineData(new[] { 2, 1, 0 })]
    [InlineData(new[] { 1, 0, 2 })]
    [InlineData(new[] { 0, 0, 2, 2, 1 })]
    public void FragmentsArePutTogetherInAnyOrder(int[] order)
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        var data = Frames.Bytes(3500);
        foreach (var part in order)
            bench.Receive(Fragment(data, part * 1480, Math.Min(1480, 3500 - (part * 1480))));
        Assert.Equal(data, Assert.Single(seen.Received));
        Assert.Equal(StackState.Never, bench.Stack.NextDeadline());
    }

    [Fact]
    public void TheLongestPacketIsPutTogetherAndOneThatIsLongerIsNot()
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        foreach (var length in new[] { 65515, 65516 })
        {
            var data = Frames.Bytes(length);
            for (var at = 0; at < length; at += 1480)
                bench.Receive(Fragment(data, at, Math.Min(1480, length - at), (ushort)length));
        }

        Assert.Equal(Frames.Bytes(65515), Assert.Single(seen.Received));
    }

    [Fact]
    public void FragmentsThatOverlapSpoilThePacket()
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        var data = Frames.Bytes(64);
        bench.Receive(Fragment(data, 0, 32));
        bench.Receive(Fragment(data, 24, 16));
        bench.Receive(Fragment(data, 32, 32));
        Assert.Empty(seen.Received);
    }

    [Theory]
    [InlineData(32, 32, 48, 16)]                            // two that are both the last
    [InlineData(32, 16, 48, 8)]
    public void NothingIsBehindTheLastFragment(int firstAt, int firstLength, int secondAt, int secondLength)
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        bench.Receive(Fragment(new byte[firstAt + firstLength], firstAt, firstLength));
        bench.Receive(Fragment(new byte[secondAt + secondLength], secondAt, secondLength));
        bench.Receive(Fragment(new byte[64], 0, 32));
        Assert.Empty(seen.Received);
    }

    [Fact]
    public void AnIncompletePacketIsGivenUpAfterAMinute()
    {
        var bench = Acquainted();
        Listen(bench);
        bench.Receive(Fragment(Frames.Bytes(2000), 0, 1480));
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, TestProtocol, Frames.Bytes(8), 99, 80, true)));     // no first one, so no error
        bench.Pass(59 * Second);
        bench.Sent();
        bench.Pass(2 * Second);
        var error = Frames.DataOf(Assert.Single(bench.Sent(), frame => Frames.TypeOf(frame) == 0x0800), out _, out _, out _);
        Assert.Equal((11, 1), (error[0], error[1]));
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void OneSenderCannotUseUpTheRoomForFragments()
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        var data = Frames.Bytes(64);
        bench.Receive(Fragment(data, 0, 32));
        for (var i = 0; i < 100; i++)
            bench.Receive(Frames.FromPeer(Frames.Ipv4("192.0.2.66", Own, TestProtocol, data, (ushort)i, 0, true)));
        bench.Receive(Fragment(data, 32, 32));
        Assert.Equal(data, Assert.Single(seen.Received));
    }

    [Fact]
    public void ALongPacketIsSentInFragments()
    {
        var bench = Acquainted();
        var data = Frames.Bytes(4000);
        Assert.True(bench.Stack.Ipv4.Send(TestProtocol, StackBench.Ip(Own), StackBench.Ip(Peer), data.AsSpan(0, 1500), data.AsSpan(1500)));
        var parts = bench.Sent().Select(frame =>
        {
            Assert.InRange(frame.Length, 1, 1514);
            var part = Frames.DataOf(frame, out _, out _, out var fragment);
            return (At: (fragment & 0x1FFF) * 8, HasMore: (fragment & 0x2000) != 0, Data: part, Id: (frame[18] << 8) | frame[19]);
        }).ToArray();
        Assert.Equal([0, 1480, 2960], parts.Select(part => part.At));
        Assert.Equal([true, true, false], parts.Select(part => part.HasMore));
        Assert.Single(parts.Select(part => part.Id).Distinct());
        Assert.Equal(data, parts.SelectMany(part => part.Data));
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void APingIsTimed()
    {
        var bench = Acquainted();
        var ping = bench.Stack.BeginPing(StackBench.Ip(Peer), 2 * Second, bench.Now, out _)!;
        var echo = Frames.DataOf(Assert.Single(bench.Sent()), out _, out _, out _);
        Assert.Equal(8, echo[0]);
        bench.Pass(Second / 4);
        var answer = Frames.Icmp(0, 0, echo[4..]);
        bench.Receive(Frames.FromPeer(Frames.Ipv4("192.0.2.21", Own, 1, answer)));               // somebody else
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(0, 0, [.. echo[4..^1], (byte)(echo[^1] ^ 1)]))));
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(0, 0, echo[4..8]))));   // cut short
        Assert.Equal(PingState.Waiting, ping.State);
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, answer)));
        Assert.Equal((PingState.Answered, Second / 4), (ping.State, ping.Nanoseconds));
        bench.Stack.EndPing(ping);
    }

    [Fact]
    public void APingWithoutAnswerEnds()
    {
        var bench = Acquainted();
        var ping = bench.Stack.BeginPing(StackBench.Ip(Peer), 2 * Second, bench.Now, out _)!;
        bench.Pass(2 * Second);
        Assert.Equal(PingState.TimedOut, ping.State);
    }

    [Fact]
    public void ARouterSaysThatAPingCannotArrive()
    {
        var bench = Acquainted();
        var ping = bench.Stack.BeginPing(StackBench.Ip(Peer), 2 * Second, bench.Now, out _)!;
        var packet = Assert.Single(bench.Sent())[14..];
        var other = (byte[])packet.Clone();
        other[24] ^= 1;                                     // not what was sent
        bench.Receive(Frames.FromPeer(Frames.Ipv4("192.0.2.1", Own, 1, Frames.Icmp(3, 1, [0, 0, 0, 0, .. other]))));
        Assert.Equal(PingState.Waiting, ping.State);
        bench.Receive(Frames.FromPeer(Frames.Ipv4("192.0.2.1", Own, 1, Frames.Icmp(3, 1, [0, 0, 0, 0, .. packet[..28]]))));
        Assert.Equal((PingState.Failed, IpFailure.HostUnreachable), (ping.State, ping.Failure));
    }

    [Theory]
    [InlineData(3, 3, IpFailure.PortUnreachable, 0)]
    [InlineData(3, 4, IpFailure.TooBig, 1400)]
    [InlineData(3, 13, IpFailure.Prohibited, 0)]
    [InlineData(11, 0, IpFailure.TimeExceeded, 0)]
    internal void AnErrorReachesItsProtocol(byte type, byte code, IpFailure failure, int mtu)
    {
        var bench = new StackBench();
        var seen = Listen(bench);
        var quoted = Frames.Ipv4(Own, Peer, TestProtocol, Frames.Bytes(8));
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(type, code, [0, 0, 5, 0x78, .. quoted]))));
        Assert.Equal((failure, mtu), Assert.Single(seen.Failures));
        // Not about a packet of this machine, or with too little of it.
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(type, code, [0, 0, 5, 0x78, .. Frames.Ipv4(Peer, Own, TestProtocol, Frames.Bytes(8))]))));
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(type, code, [0, 0, 5, 0x78, .. quoted[..27]]))));
        Assert.Single(seen.Failures);
    }

    [Fact]
    public void ARedirectChangesNothing()
    {
        var bench = Acquainted();
        bench.Receive(Frames.FromPeer(Frames.Ipv4(StackBench.Gateway, Own, 1, Frames.Icmp(5, 1, [192, 0, 2, 66, .. Frames.Ipv4(Own, "198.51.100.1", 6, Frames.Bytes(8))]))));
        bench.Stack.BeginPing(StackBench.Ip("198.51.100.1"), Second, bench.Now, out _);
        Assert.Equal(Frames.Arp(1, StackBench.OwnCard, Own, 0, StackBench.Gateway), Assert.Single(bench.Sent()));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.8.8.8")]
    [InlineData(Own)]
    public void TheMachineReachesItself(string address)
    {
        var bench = new StackBench();
        var ping = bench.Stack.BeginPing(StackBench.Ip(address), Second, bench.Now, out _)!;
        bench.Pass(0);
        Assert.Equal(PingState.Answered, ping.State);
        Assert.Empty(bench.Sent());                         // none of it left the machine
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void ACardThatIsGoneLeavesNothing()
    {
        var bench = Acquainted();
        bench.Receive(Fragment(Frames.Bytes(2000), 0, 1480));
        bench.Stack.RemoveInterface(bench.Card, bench.Now);
        Assert.Empty(bench.Stack.Routes.All);
        Assert.Equal(StackState.Never, bench.Stack.NextDeadline());
        Assert.False(bench.Stack.Ipv4.TryFindSource(StackBench.Ip(Peer), out _));
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void TheClosestRouteIsTakenAndThenTheFirst()
    {
        var table = new RouteTable();
        var bench = new StackBench(hasAddress: false);
        var other = bench.Stack.AddInterface("other", StackBench.PeerCard, 1500, new Deaf())!;
        other.IsUp = true;
        var everything = IpPrefix.OfV4(IpAddress.Any4, 0);
        table.TryAdd(new Route(everything, other, StackBench.Ip("10.0.0.2")));
        table.TryAdd(new Route(everything, bench.Card, StackBench.Ip("10.0.0.1")));
        table.TryAdd(new Route(IpPrefix.OfV4(StackBench.Ip("198.51.100.0"), 24), bench.Card, IpAddress.Any4));
        Assert.Same(other, table.Find(StackBench.Ip("8.8.8.8"))!.Interface);
        Assert.Same(bench.Card, table.Find(StackBench.Ip("198.51.100.4"))!.Interface);
        other.IsUp = false;
        Assert.Same(bench.Card, table.Find(StackBench.Ip("8.8.8.8"))!.Interface);
    }

    [Fact]
    public void DamagedFramesDoNoHarm()
    {
        var bench = Acquainted();
        Listen(bench);
        var random = new Random(88);
        byte[][] good =
        [
            Frames.Arp(1, StackBench.PeerCard, Peer, 0, Own),
            Frames.Arp(2, StackBench.PeerCard, Peer, StackBench.OwnCard, Own),
            Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(8, 0, Frames.Bytes(60)), options: [7, 7, 4, 0, 0, 0, 0, 0])),
            Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(3, 4, [0, 0, 5, 0x78, .. Frames.Ipv4(Own, Peer, TestProtocol, Frames.Bytes(8))]))),
            Fragment(Frames.Bytes(400), 0, 200),
            Fragment(Frames.Bytes(400), 200, 200),
        ];
        for (var i = 0; i < 200_000; i++)
        {
            var frame = (byte[])good[random.Next(good.Length)].Clone();
            for (var n = random.Next(4); n >= 0; n--)
                frame[random.Next(14, frame.Length)] = (byte)random.Next(256);
            // A right checksum, or most would get no further.
            if (Frames.TypeOf(frame) == 0x0800 && random.Next(8) != 0)
            {
                var headerBytes = Math.Min((frame[14] & 0xF) * 4, frame.Length - 14);
                if (headerBytes >= 12)
                {
                    frame[24] = frame[25] = 0;
                    var sum = Frames.Checksum(frame.AsSpan(14, headerBytes));
                    frame[24] = (byte)(sum >> 8);
                    frame[25] = (byte)sum;
                }
            }

            bench.Receive(random.Next(4) == 0 ? frame[..random.Next(frame.Length)] : frame);
            if (i % 1000 == 0)
            {
                bench.Pass(Second);
                bench.Sent();
            }
        }

        bench.Pass(200 * Second);
        Assert.Equal(0, bench.Lost);
    }

    private static byte[] Fragment(byte[] data, int at, int length, ushort identification = 7) =>
        Frames.FromPeer(Frames.Ipv4(Peer, Own, TestProtocol, data[at..(at + length)], identification, at, at + length < data.Length));

    private static StackBench Acquainted()
    {
        var bench = new StackBench();
        bench.Stack.BeginPing(StackBench.Ip(Peer), 1, bench.Now, out _);
        bench.Introduce(Peer, StackBench.PeerCard);
        bench.Pass(1);
        bench.Sent();
        return bench;
    }

    private static void AskForEcho(StackBench bench, byte[] content, out byte[] answer)
    {
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(8, 0, [0x12, 0x34, 0, 1, .. content]))));
        Assert.Equal(0x0806, Frames.TypeOf(Assert.Single(bench.Sent())));
        bench.Introduce(Peer, StackBench.PeerCard);
        answer = Frames.DataOf(Assert.Single(bench.Sent()), out var source, out var destination, out _);
        Assert.Equal((Own, Peer), (source, destination));
    }

    private static Listener Listen(StackBench bench)
    {
        var listener = new Listener();
        bench.Stack.Ipv4.Register(TestProtocol, listener);
        return listener;
    }

    private sealed class Listener : ITransport
    {
        public List<byte[]> Received { get; } = [];

        public List<(IpFailure Failure, int Mtu)> Failures { get; } = [];

        public void Receive(in Datagram datagram) => Received.Add(datagram.Data.ToArray());

        public bool Failed(IpAddress source, IpAddress destination, IpFailure failure, int mtu, ReadOnlySpan<byte> data)
        {
            Assert.Equal((StackBench.Ip(Own), StackBench.Ip(Peer)), (source, destination));
            Assert.Equal(Frames.Bytes(8), data[..8].ToArray());
            Failures.Add((failure, mtu));
            return true;
        }
    }

    private sealed class Deaf : ILink
    {
        public NetOffloads Offloads => NetOffloads.None;

        public void Send(Packet packet)
        {
        }
    }
}
