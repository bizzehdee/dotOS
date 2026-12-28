using DotKernel.Abi;
using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>UDP (#88).</summary>
public sealed class UdpTests
{
    private const string Own = StackBench.Own;
    private const string Peer = StackBench.Peer;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1472)]
    [InlineData(1473)]                                      // the first that takes two packets
    [InlineData(65507)]
    public void AMessageGoesBothWays(int length)
    {
        var bench = new StackBench();
        var inbox = Open(bench, 5000);
        var data = Frames.Bytes(length);
        var message = Frames.Udp(Peer, Own, 7, 5000, data);
        for (var at = 0; at < message.Length; at += 1480)
            bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, message[at..Math.Min(at + 1480, message.Length)], offset: at, hasMore: at + 1480 < message.Length)));
        Assert.Equal((StackBench.Ip(Peer), (ushort)7), (inbox.Next!.Source, inbox.Next.Port));
        Assert.Equal(data, inbox.Next.Data.ToArray());
        inbox.RemoveNext();
        Assert.Null(inbox.Next);

        bench.Stack.BeginPing(StackBench.Ip(Peer), 1, bench.Now, out _);
        bench.Introduce(Peer, StackBench.PeerCard);
        bench.Sent();
        Assert.Equal(Status.Ok, bench.Stack.Udp.Send(IpAddress.Any4, 5000, StackBench.Ip(Peer), 7, data));
        var parts = bench.Sent().SelectMany(frame => Frames.DataOf(frame, out _, out _, out _)).ToArray();
        Assert.Equal(Frames.Udp(Own, Peer, 5000, 7, data), parts);
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void AWrongChecksumIsDroppedAndNoneIsAllowed()
    {
        var bench = new StackBench();
        var inbox = Open(bench, 5000);
        var wrong = Frames.Udp(Peer, Own, 7, 5000, [1, 2, 3]);
        wrong[8] ^= 1;
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, wrong)));
        Assert.Null(inbox.Next);
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, wrong)), isChecksumGood: true);          // the card is believed
        Assert.NotNull(inbox.Next);
        inbox.RemoveNext();
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, Frames.Udp(Peer, Own, 7, 5000, [4], hasChecksum: false))));
        Assert.Equal([4], inbox.Next!.Data.ToArray());
    }

    [Theory]
    [InlineData(7)]                                         // shorter than a header
    [InlineData(200)]                                       // longer than the packet
    public void AWrongLengthIsDropped(byte length)
    {
        var bench = new StackBench();
        var inbox = Open(bench, 5000);
        var message = Frames.Udp(Peer, Own, 7, 5000, [1, 2, 3], hasChecksum: false);
        message[5] = length;
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, message)));
        Assert.Null(inbox.Next);
        Assert.Empty(bench.Sent());
    }

    [Fact]
    public void AClosedPortIsReported()
    {
        var bench = new StackBench();
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, "192.0.2.255", 17, Frames.Udp(Peer, "192.0.2.255", 7, 9, [1]))));
        Assert.Empty(bench.Sent());                         // not when everybody was asked
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, Frames.Udp(Peer, Own, 7, 9, [1]))));
        bench.Introduce(Peer, StackBench.PeerCard);
        var error = Frames.DataOf(bench.Sent()[^1], out _, out _, out _);
        Assert.Equal((3, 3), (error[0], error[1]));
    }

    [Fact]
    public void WhatIsForEverybodyReachesNoProgram()
    {
        var bench = new StackBench();
        var inbox = Open(bench, 5000);
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, "255.255.255.255", 17, Frames.Udp(Peer, "255.255.255.255", 7, 5000, [1])), Frames.Everybody));
        Assert.Null(inbox.Next);
    }

    [Fact]
    public void AnInboxHasLimitedRoom()
    {
        var bench = new StackBench();
        var inbox = Open(bench, 5000);
        for (var i = 0; i < 10_000; i++)
            bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, Frames.Udp(Peer, Own, 7, 5000, new byte[1000]))));
        var count = 0;
        for (; inbox.Next != null; count++)
            inbox.RemoveNext();
        Assert.Equal(256, count);
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, Frames.Udp(Peer, Own, 7, 5000, [1]))));
        Assert.NotNull(inbox.Next);
    }

    [Fact]
    public void PortsAreGivenOnceAndCannotBeGuessed()
    {
        var bench = new StackBench();
        Open(bench, 5000);
        ushort number = 5000;
        Assert.Equal(Status.AlreadyExists, bench.Stack.Udp.Open(IpAddress.Any4, ref number, new UdpInbox(() => { })));
        Assert.Equal(Status.NotFound, bench.Stack.Udp.Open(StackBench.Ip(Peer), ref number, new UdpInbox(() => { })));
        var given = new HashSet<ushort> { 5000 };
        var status = Status.Ok;
        while (status == Status.Ok)
        {
            number = 0;
            status = bench.Stack.Udp.Open(IpAddress.Any4, ref number, new UdpInbox(() => { }));
            Assert.True(status != Status.Ok || (number >= 49152 && given.Add(number)));
        }

        Assert.Equal(Status.QuotaExceeded, status);
        Assert.Equal(128, given.Count);
        Assert.InRange(given.Max() - given.Where(each => each != 5000).Min(), 13_000, 16_383);              // not one after the other
    }

    [Fact]
    public void ASocketOfTheLoopbackAddressIsNotReachedFromOutside()
    {
        var bench = new StackBench();
        ushort number = 5000;
        var inbox = new UdpInbox(() => { });
        Assert.Equal(Status.Ok, bench.Stack.Udp.Open(IpAddress.Loopback4, ref number, inbox));
        bench.Receive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, Frames.Udp(Peer, Own, 7, 5000, [1]))));
        Assert.Null(inbox.Next);
        Assert.Equal(Status.Ok, bench.Stack.Udp.Send(IpAddress.Any4, 6000, IpAddress.Loopback4, 5000, [2]));
        bench.Pass(0);
        Assert.Equal([2], inbox.Next!.Data.ToArray());
    }

    [Fact]
    public void WhatCannotBeSentIsRefused()
    {
        var bench = new StackBench();
        var udp = bench.Stack.Udp;
        Assert.Equal(Status.InvalidArgument, udp.Send(IpAddress.Any4, 1, StackBench.Ip(Peer), 2, new byte[65508]));
        Assert.Equal(Status.InvalidArgument, udp.Send(IpAddress.Any4, 1, StackBench.Ip(Peer), 0, [1]));
        Assert.Equal(Status.NotFound, udp.Send(IpAddress.Any4, 1, IpAddress.Broadcast4, 2, [1]));
        Assert.Equal(Status.NotFound, udp.Send(IpAddress.Any4, 1, StackBench.Ip("192.0.2.255"), 2, [1]));
        Assert.Equal(Status.NotFound, new StackBench(hasAddress: false).Stack.Udp.Send(IpAddress.Any4, 1, StackBench.Ip(Peer), 2, [1]));
    }

    private static UdpInbox Open(StackBench bench, ushort port)
    {
        var inbox = new UdpInbox(() => { });
        Assert.Equal(Status.Ok, bench.Stack.Udp.Open(IpAddress.Any4, ref port, inbox));
        return inbox;
    }
}
