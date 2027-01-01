using DotOS.Abi;
using DotOS.Drivers.Net;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.NetworkSubsystem;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers.Network;

[Collection(BlockCollection.Name)]
public sealed class ServiceTests
{
    private const string Own = StackBench.Own;
    private const string Peer = StackBench.Peer;
    private const ulong Second = StackBench.Second;
    private static readonly IpAddress PeerAddress = StackBench.Ip(Peer);

    [Fact]
    public void OnlyWhoHasTheRoleLooksOrReaches()
    {
        var bench = new ServiceBench();
        foreach (var (badge, mayLook) in new[] { (1UL, false), (ServiceRoles.Admin, false), (ServiceRoles.Subscriber, true) })
        {
            var caller = bench.As(badge);
            var expected = mayLook ? Status.Ok : Status.MissingRights;
            Assert.Equal(expected, caller.NextInterface(0, out var number, out _, out _, out _, out _));
            Assert.Equal(expected, caller.AddressAt(mayLook ? number : 1, 0, out _, out _, out _));
            Assert.Equal(mayLook ? Status.NotFound : Status.MissingRights, caller.RouteAt(0, out _, out _, out _, out _, out _, out _));
            Assert.Equal(mayLook ? Status.NotFound : Status.MissingRights, caller.ServerAt(ServerKind.Names, 0, out _, out _, out _));
            Assert.Equal(expected, caller.Watch(Signal()));
            Assert.Equal(Status.MissingRights, caller.BeginLookup("localhost", AddressKinds.Both, Signal(), out _));
            Assert.Equal(Status.MissingRights, caller.OpenForApp(1, AppAccess.Local, [], Signal(), out _));
            Assert.Equal(Status.MissingRights, caller.BeginPing(0, IpAddress.Loopback4.Low, 1000, Signal(), out _));
            Assert.Equal(Status.MissingRights, caller.OpenUdp(0, 0, 0, Signal(), out _, out _));
            Assert.Equal(Status.MissingRights, caller.OpenTcp(0, IpAddress.Loopback4.Low, 80, Signal(), out _));
            Assert.Equal(Status.MissingRights, caller.ListenTcp(0, 0, 0, Signal(), out _, out _));
        }
    }

    [Fact]
    public void InterfacesAddressesAndRoutesAreListed()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        var user = bench.User();
        Assert.Equal(Status.Ok, user.NextInterface(0, out var loopback, out var name, out var isUp, out _, out _));
        Assert.Equal((1UL, "loopback", true), (loopback, name, isUp));
        Assert.Equal(Status.Ok, user.NextInterface(loopback, out var card, out name, out isUp, out var hardware, out var mtu));
        Assert.Equal(("card.0", true, StackBench.OwnCard, 1500u), (name, isUp, hardware, mtu));
        Assert.Equal(Status.NotFound, user.NextInterface(card, out _, out _, out _, out _, out _));
        // The first is that of IPv6 for the cable, which is still tried and so not listed.
        Assert.Equal(Status.Ok, user.AddressAt(card, 0, out _, out var low, out var prefix));
        Assert.Equal((StackBench.Ip(Own).Low, 24u), (low, prefix));
        Assert.Equal(Status.NotFound, user.AddressAt(card, 1, out _, out _, out _));
        Assert.Equal(Status.NotFound, user.AddressAt(99, 0, out _, out _, out _));
        Assert.Equal(Status.Ok, user.RouteAt(1, out var through, out _, out _, out prefix, out _, out var gateway));
        Assert.Equal((card, 0u, StackBench.Ip(StackBench.Gateway).Low), (through, prefix, gateway));
        Assert.Equal(Status.NotFound, user.RouteAt(2, out _, out _, out _, out _, out _, out _));
    }

    [Fact]
    public void WatchersAreToldAndForgottenWhenTheyAreGone()
    {
        var bench = new ServiceBench();
        var first = Signal();
        var second = Signal();
        var user = bench.User();
        Assert.Equal(Status.Ok, user.Watch(first));
        Assert.Equal(Status.Ok, first.Poll(out _));         // at once, for what is there
        Assert.Equal(Status.Ok, user.Watch(second));        // in place of the first
        second.Poll(out _);
        Assert.True(bench.Add());
        Assert.Equal(Status.InvalidHandle, first.Close());
        Assert.Equal(Status.Ok, second.Poll(out _));
        bench.Remove();
        Assert.Equal(Status.Ok, second.Poll(out _));

        // As many as there may be; those that are gone make room when something changes.
        var others = Enumerable.Range(1, 15).Select(i => (Signal: Signal(), Status: Status.Ok)).ToArray();
        for (var i = 0; i < others.Length; i++)
            Assert.Equal(Status.Ok, bench.User((ulong)i + 1).Watch(others[i].Signal));
        Assert.Equal(Status.QuotaExceeded, bench.User(100).Watch(Signal()));
        others[0].Signal.Close();
        Assert.True(bench.Add(2));
        Assert.Equal(Status.Ok, bench.User(100).Watch(Signal()));
    }

    [Fact]
    public void APingIsAnsweredToWhoAskedForIt()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        var user = bench.User();
        var done = Signal();
        Assert.Equal(Status.Ok, user.BeginPing(0, PeerAddress.Low, 1000, done, out var ping));
        bench.Arrive(Frames.Arp(2, StackBench.PeerCard, Peer, StackBench.OwnCard, Own));
        var echo = Frames.DataOf(bench.Sent()[^1], out _, out _, out _);
        Assert.Equal(Status.WouldBlock, user.EndPing(ping, out _, out _));
        Assert.Equal(Status.WouldBlock, done.Poll(out _));
        bench.Work(Second / 2);
        bench.Arrive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(0, 0, echo[4..]))));
        Assert.Equal(Status.Ok, done.Poll(out _));
        Assert.Equal(Status.NotFound, bench.User(5).EndPing(ping, out _, out _));
        Assert.Equal(Status.Ok, user.EndPing(ping, out var result, out var nanoseconds));
        Assert.Equal((PingResult.Answered, Second / 2), (result, nanoseconds));
        Assert.Equal(Status.NotFound, user.EndPing(ping, out _, out _));
    }

    [Fact]
    public void PingsThatNobodyEndsAreForgotten()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        var user = bench.User();
        Assert.Equal(Status.InvalidArgument, user.BeginPing(0, PeerAddress.Low, 0, Signal(), out _));
        Assert.Equal(Status.InvalidArgument, user.BeginPing(0, PeerAddress.Low, 60_001, Signal(), out _));
        Assert.Equal(Status.NotFound, user.BeginPing(0x20010DB800000000, 1, 1000, Signal(), out _));        // no router told of that
        for (var i = 0; i < 32; i++)
            Assert.Equal(Status.Ok, user.BeginPing(0, PeerAddress.Low, 1000, Signal(), out _));
        Assert.Equal(Status.QuotaExceeded, user.BeginPing(0, PeerAddress.Low, 1000, Signal(), out _));
        bench.Work(Second);
        bench.Work(10 * Second);
        var done = Signal();
        Assert.Equal(Status.Ok, user.BeginPing(0, PeerAddress.Low, 1000, done, out var ping));
        bench.Work(Second);
        Assert.Equal(Status.Ok, done.Poll(out _));
        Assert.Equal(Status.Ok, user.EndPing(ping, out var result, out _));
        Assert.Equal(PingResult.TimedOut, result);
    }

    [Fact]
    public void OnlyApiNativeOpensSessionsForAppsAndDoesNothingElse()
    {
        var bench = new ServiceBench();
        Assert.Equal(Status.MissingRights, bench.User().OpenForApp(1, AppAccess.Local, [], Signal(), out _));
        var maker = bench.As(ServiceRoles.AppNetwork);
        Assert.Equal(Status.InvalidArgument, maker.OpenForApp(0, AppAccess.Local, [], Signal(), out _));
        Assert.Equal(Status.MissingRights, maker.OpenTcp(0, IpAddress.Loopback4.Low, 80, Signal(), out _));
        Assert.Equal(Status.MissingRights, maker.NextInterface(0, out _, out _, out _, out _, out _));
        Assert.Equal(Status.MissingRights, maker.BeginLookup("localhost", AddressKinds.Both, Signal(), out _));
    }

    [Fact]
    public void AppsAreKeptApart()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        var first = App(bench, 7, out _);
        var second = App(bench, 8, out _);
        Assert.Equal(Status.Ok, first.BeginLookup("localhost", AddressKinds.V4, Signal(), out var lookup));
        Assert.Equal(Status.NotFound, second.EndLookup(lookup, out _, out _));
        Assert.Equal(Status.Ok, App(bench, 7, out _).EndLookup(lookup, out _, out _));      // the same session

        // Each has its own limits.
        for (var i = 0; i < 4; i++)
            Assert.Equal(Status.Ok, first.BeginLookup("localhost", AddressKinds.V4, Signal(), out _));
        Assert.Equal(Status.QuotaExceeded, first.BeginLookup("localhost", AddressKinds.V4, Signal(), out _));
        for (var i = 0; i < 16; i++)
            Assert.Equal(Status.Ok, first.OpenTcp(0, PeerAddress.Low, 80, Signal(), out _));
        Assert.Equal(Status.QuotaExceeded, first.OpenTcp(0, PeerAddress.Low, 80, Signal(), out _));
        for (var i = 0; i < 8; i++)
            Assert.Equal(Status.Ok, first.OpenUdp(Signal(), out _));
        Assert.Equal(Status.QuotaExceeded, first.OpenUdp(Signal(), out _));
        Assert.Equal(Status.Ok, second.BeginLookup("localhost", AddressKinds.V4, Signal(), out _));
        Assert.Equal(Status.Ok, second.OpenTcp(0, PeerAddress.Low, 80, Signal(), out _));
        Assert.Equal(Status.Ok, second.OpenUdp(Signal(), out _));
        Assert.Equal(Status.Ok, bench.User().OpenTcp(0, PeerAddress.Low, 80, Signal(), out _));
    }

    [Fact]
    public void ASessionGoesWithItsApp()
    {
        var bench = new ServiceBench();
        var app = App(bench, 7, out var life);
        bench.Work(6 * Second);
        Assert.Equal(Status.Ok, app.OpenUdp(Signal(), out _));
        life.Close();
        bench.Work(6 * Second);
        Assert.Equal(Status.PeerDied, app.OpenUdp(Signal(), out _));
        Assert.Equal(Status.PeerDied, app.OpenTcp(0, IpAddress.Loopback4.Low, 80, Signal(), out _));
        Assert.Equal(Status.PeerDied, app.BeginLookup("localhost", AddressKinds.V4, Signal(), out _));

        // One that was started again has another life, though the first was not missed yet.
        App(bench, 9, out life);
        app = App(bench, 9, out _);
        life.Close();
        bench.Work(6 * Second);
        Assert.Equal(Status.Ok, app.OpenUdp(Signal(), out _));
    }

    [Fact]
    public void AnAppHearsOnlyFromWhomItWroteTo()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        var arrived = Signal();
        Assert.Equal(Status.Ok, App(bench, 7, out _).OpenUdp(arrived, out var endpoint));
        var socket = new UdpSocketProxy(endpoint);
        Assert.Equal(Status.Ok, socket.Send(0, PeerAddress.Low, 7, [1]));
        bench.Arrive(Frames.Arp(2, StackBench.PeerCard, Peer, StackBench.OwnCard, Own));
        Frames.UdpDataOf(bench.Sent()[^1], out _, out _, out var port, out _);
        void Give(string from, ushort fromPort, byte data) => bench.Arrive(Frames.FromPeer(Frames.Ipv4(from, Own, 17, Frames.Udp(from, Own, fromPort, port, [data]))));
        Give(Peer, 8, 1);
        Give("192.0.2.21", 7, 2);
        Assert.Equal(Status.WouldBlock, arrived.Poll(out _));
        Assert.Equal(Status.WouldBlock, socket.Receive(out _, out _, out _, out _));
        Give(Peer, 7, 3);
        Assert.Equal(Status.Ok, arrived.Poll(out _));
        Assert.Equal(Status.Ok, socket.Receive(out _, out var low, out var fromPort, out var data));
        Assert.Equal((PeerAddress.Low, (ushort)7, (byte)3), (low, fromPort, data[0]));

        // 32 others are remembered, and this one is not any more.
        for (ushort i = 100; i < 132; i++)
            Assert.Equal(Status.Ok, socket.Send(0, PeerAddress.Low, i, [1]));
        Give(Peer, 7, 4);
        Assert.Equal(Status.WouldBlock, socket.Receive(out _, out _, out _, out _));
        Give(Peer, 100, 5);
        Assert.Equal(Status.Ok, socket.Receive(out _, out _, out _, out data));
        Assert.Equal(5, data[0]);
    }

    [Fact]
    public void AnAppReachesOnlyWhomItMayTalkTo()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        var outside = StackBench.Ip("8.8.8.8");
        var own = StackBench.Ip(Own);
        (AppAccess Access, IpAddress Address)[] all = [(AppAccess.Machine, IpAddress.Loopback4), (AppAccess.Machine, own), (AppAccess.Local, PeerAddress), (AppAccess.Internet, outside)];
        foreach (var access in new[] { AppAccess.Machine, AppAccess.Local, AppAccess.Internet })
        {
            var app = App(bench, (ulong)access, out _, access);
            Assert.Equal(Status.Ok, app.OpenUdp(Signal(), out var endpoint));
            foreach (var (needed, address) in all)
            {
                Assert.Equal(needed != access, app.OpenTcp(address.High, address.Low, 80, Signal(), out _) == Status.MissingRights);
                Assert.Equal(needed != access, new UdpSocketProxy(endpoint).Send(address.High, address.Low, 80, [1]) == Status.MissingRights);
            }

            // A question about a name goes to a server outside.
            Assert.Equal(Status.Ok, app.BeginLookup("LocalHost.", AddressKinds.Both, Signal(), out _));
            Assert.Equal(access != AppAccess.Internet, app.BeginLookup("example.com", AddressKinds.Both, Signal(), out _) == Status.MissingRights);
        }
    }

    [Fact]
    public void OnlyThoseWhomAnAppMayTalkToConnectToIt()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        byte[] ports = [6, 0, 80, 17, 0, 53];
        var waiting = App(bench, 1, out _, AppAccess.Local, ports);
        Assert.Equal(Status.MissingRights, waiting.ListenTcp(80, Signal(), out _));                  // the owner has not agreed
        Assert.Equal(Status.MissingRights, waiting.ListenUdp(53, Signal(), out _));
        var app = App(bench, 1, out _, AppAccess.Local | AppAccess.Listen, ports);
        Assert.Equal(Status.MissingRights, app.ListenTcp(53, Signal(), out _));                      // that is the one of UDP
        Assert.Equal(Status.MissingRights, app.ListenUdp(80, Signal(), out _));
        Assert.Equal(Status.InvalidArgument, app.ListenTcp(0, Signal(), out _));
        var arrived = Signal();
        Assert.Equal(Status.Ok, app.ListenTcp(80, arrived, out _));
        Assert.Equal(Status.AlreadyExists, app.ListenTcp(80, Signal(), out _));

        // From the internet it looks like a port where nobody listens; the peer gets an answer to its SYN.
        bench.Arrive(Frames.Arp(1, StackBench.PeerCard, Peer, StackBench.OwnCard, Own), Frames.Arp(1, StackBench.PeerCard, StackBench.Gateway, StackBench.OwnCard, Own));
        Assert.Equal(TcpFlags.Reset | TcpFlags.Acknowledge, AnswerToSyn(bench, "8.8.8.8", 80));
        Assert.Equal(TcpFlags.Reset | TcpFlags.Acknowledge, AnswerToSyn(bench, Peer, 81));
        Assert.Equal(TcpFlags.Synchronize | TcpFlags.Acknowledge, AnswerToSyn(bench, Peer, 80));

        Assert.Equal(Status.Ok, app.ListenUdp(53, Signal(), out var endpoint));
        var socket = new UdpSocketProxy(endpoint);
        bench.Arrive(Frames.FromPeer(Frames.Ipv4("8.8.8.8", Own, 17, Frames.Udp("8.8.8.8", Own, 7, 53, [1]))));
        Assert.Equal(Status.WouldBlock, socket.Receive(out _, out _, out _, out _));
        bench.Arrive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, Frames.Udp(Peer, Own, 7, 53, [2]))));  // to whom it never wrote
        Assert.Equal(Status.Ok, socket.Receive(out _, out _, out _, out var data));
        Assert.Equal([2], data);
    }

    [Fact]
    public void WhatAnAppMayNoLongerDoEndsAtOnce()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        byte[] ports = [6, 0, 80];
        const AppAccess all = AppAccess.Local | AppAccess.Listen;
        var app = App(bench, 7, out _, all, ports);
        var other = App(bench, 8, out _);
        var changed = Signal();
        Assert.Equal(Status.Ok, app.OpenTcp(0, PeerAddress.Low, 80, changed.ForSignalling(out _), out var connection));
        Assert.Equal(Status.Ok, app.ListenTcp(80, Signal(), out var listener));
        Assert.Equal(Status.Ok, app.OpenUdp(Signal(), out var udp));
        Assert.Equal(Status.Ok, other.OpenUdp(Signal(), out var others));
        changed.Poll(out _);
        App(bench, 7, out _, all | AppAccess.Internet, ports);                                       // more: everything stays
        Assert.Equal(Status.Ok, new TcpSocketProxy(connection).GetState(out _, out _, out _, out _, out _, out _, out _));

        Assert.Equal(Status.MissingRights, bench.User().EndApp(7));
        Assert.Equal(Status.Ok, bench.As(ServiceRoles.AppNetwork).EndApp(7));
        Assert.Equal(Status.Ok, changed.Poll(out _));                                                // whoever waits hears of it
        Assert.Equal(Status.PeerDied, new TcpSocketProxy(connection).GetState(out _, out _, out _, out _, out _, out _, out _));
        Assert.Equal(Status.PeerDied, new TcpListenerProxy(listener).Accept(Signal(), out _));
        Assert.Equal(Status.PeerDied, new UdpSocketProxy(udp).Send(0, PeerAddress.Low, 7, [1]));
        Assert.Equal(Status.PeerDied, app.OpenUdp(Signal(), out _));
        Assert.Equal(Status.Ok, new UdpSocketProxy(others).Send(0, PeerAddress.Low, 7, [1]));

        // With less than before the same happens, but the session stays.
        app = App(bench, 7, out _, all, ports);
        Assert.Equal(Status.Ok, app.ListenTcp(80, Signal(), out listener));
        App(bench, 7, out _, AppAccess.Local, ports);
        Assert.Equal(Status.PeerDied, new TcpListenerProxy(listener).Accept(Signal(), out _));
        Assert.Equal(Status.Ok, app.OpenUdp(Signal(), out _));
    }

    [Fact]
    public void ASocketSignalsWhateverNotificationItWasGivenLast()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        var user = bench.User();
        var (firsts, seconds) = (new[] { Signal(), Signal(), Signal() }, new[] { Signal(), Signal(), Signal() });
        Assert.Equal(Status.Ok, user.ListenTcp(0, 0, 80, firsts[0], out var listener, out _));
        Assert.Equal(Status.Ok, user.OpenTcp(0, IpAddress.Loopback4.Low, 80, firsts[1], out var connection));
        Assert.Equal(Status.Ok, user.OpenUdp(0, 0, 5000, firsts[2], out var udp, out _));
        Assert.Equal(Status.Ok, new TcpListenerProxy(listener).Watch(seconds[0]));
        Assert.Equal(Status.Ok, new TcpSocketProxy(connection).Watch(seconds[1]));
        Assert.Equal(Status.Ok, new UdpSocketProxy(udp).Watch(seconds[2]));

        bench.Work(1);
        bench.Work(1);
        bench.Arrive(Frames.Arp(1, StackBench.PeerCard, Peer, 0, Own), Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, Frames.Udp(Peer, Own, 7, 5000, [1]))));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(Status.Ok, seconds[i].Poll(out _));
            Assert.NotEqual(Status.Ok, firsts[i].Poll(out _));
        }

        // They live as long as whoever has that one, and not the one before.
        bench.Work(6 * Second);
        Assert.Equal(Status.AlreadyExists, user.OpenUdp(0, 0, 5000, Signal(), out _, out _));
        seconds[2].Close();
        bench.Work(6 * Second);
        Assert.Equal(Status.Ok, user.OpenUdp(0, 0, 5000, Signal(), out _, out _));
        Assert.Equal(Status.PeerDied, new UdpSocketProxy(udp).Watch(Signal()));
    }

    private static TcpFlags AnswerToSyn(ServiceBench bench, string from, ushort port)
    {
        bench.Sent();
        bench.Arrive(Frames.FromPeer(Frames.Ipv4(from, Own, 6, Syn(from, port))));
        bench.Work(Second);
        var answer = bench.Sent().First(frame => frame[12] == 8 && frame[13] == 0 && frame[23] == 6);
        return (TcpFlags)answer[14 + 20 + 13];
    }

    private static byte[] Syn(string from, ushort port)
    {
        byte[] segment = [0x30, 0x39, (byte)(port >> 8), (byte)port, 0, 0, 0, 1, 0, 0, 0, 0, 0x50, 2, 0x20, 0, 0, 0, 0, 0];
        var checksum = InternetChecksum.Finish(InternetChecksum.Add(InternetChecksum.OfAddresses(StackBench.Ip(from), StackBench.Ip(Own), 6, segment.Length), segment));
        segment[16] = (byte)(checksum >> 8);
        segment[17] = (byte)checksum;
        return segment;
    }

    private static AppNetworkProxy App(ServiceBench bench, ulong app, out Notification life, AppAccess access = AppAccess.Machine | AppAccess.Local | AppAccess.Internet, byte[]? ports = null)
    {
        life = Signal();
        Assert.Equal(Status.Ok, bench.As(ServiceRoles.AppNetwork).OpenForApp(app, access, ports ?? [], life.ForSignalling(out _), out var session));
        return new AppNetworkProxy(session);
    }

    [Fact]
    public void AnAppPingsWhereItMayTalkTo()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        var local = App(bench, 7, out var life, AppAccess.Local);
        var other = App(bench, 8, out var otherLife, AppAccess.Machine);
        Assert.Equal(Status.MissingRights, local.BeginPing(0, IpAddress.Loopback4.Low, 1000, Signal(), out _));
        Assert.Equal(Status.MissingRights, local.BeginPing(0, StackBench.Ip("198.51.100.7").Low, 1000, Signal(), out _));
        Assert.Equal(Status.MissingRights, other.BeginPing(0, PeerAddress.Low, 1000, Signal(), out _));
        Assert.Equal(Status.InvalidArgument, local.BeginPing(0, PeerAddress.Low, 0, Signal(), out _));
        Assert.Empty(bench.Sent());
        var done = Signal();
        Assert.Equal(Status.Ok, local.BeginPing(0, PeerAddress.Low, 1000, done, out var ping));
        for (var i = 1; i < Pings.MostOfOneApp; i++)
            Assert.Equal(Status.Ok, local.BeginPing(0, PeerAddress.Low, 1000, Signal(), out _));
        Assert.Equal(Status.QuotaExceeded, local.BeginPing(0, PeerAddress.Low, 1000, Signal(), out _));
        // Another app has its own, and nothing of this one's.
        Assert.Equal(Status.Ok, other.BeginPing(0, IpAddress.Loopback4.Low, 1000, Signal(), out _));
        Assert.Equal(Status.NotFound, other.EndPing(ping, out _, out _));
        bench.Work(Second);
        Assert.Equal(Status.Ok, done.Poll(out _));
        Assert.Equal(Status.Ok, local.EndPing(ping, out var result, out _));
        Assert.Equal(PingResult.TimedOut, result);
        Assert.Equal(Status.Ok, bench.As(ServiceRoles.AppNetwork).EndApp(7));
        Assert.Equal(Status.PeerDied, local.BeginPing(0, PeerAddress.Low, 1000, Signal(), out _));
        life.Close();
        otherLife.Close();
    }

    [Fact]
    public void ANameIsLookedUpForWhoAskedForIt()
    {
        var bench = new ServiceBench();
        var user = bench.User();
        var done = Signal();
        Assert.Equal(Status.InvalidArgument, user.BeginLookup("no name", AddressKinds.Both, Signal(), out _));
        // What is known at once is told at once.
        Assert.Equal(Status.Ok, user.BeginLookup("localhost", AddressKinds.Both, done, out var lookup));
        Assert.Equal(Status.Ok, done.Poll(out _));
        Assert.Equal(Status.NotFound, bench.User(5).EndLookup(lookup, out _, out _));
        Assert.Equal(Status.Ok, user.EndLookup(lookup, out var result, out var addresses));
        Assert.Equal(LookupResult.Found, result);
        Assert.Equal([.. new byte[15], 1, .. new byte[10], 255, 255, 127, 0, 0, 1], addresses);
        Assert.Equal(Status.NotFound, user.EndLookup(lookup, out _, out _));

        // No network has named a server.
        var other = Signal();
        Assert.Equal(Status.Ok, user.BeginLookup("example", AddressKinds.V4, other, out lookup));
        Assert.Equal(Status.Ok, other.Poll(out _));
        bench.Work(9 * Second);
        Assert.Equal(Status.Ok, user.EndLookup(lookup, out result, out addresses));
        Assert.Equal((LookupResult.NoServer, 0), (result, addresses.Length));

        Assert.Equal(Status.Ok, user.BeginLookup("example", AddressKinds.V4, Signal(), out lookup));
        bench.Work(11 * Second);
        Assert.Equal(Status.NotFound, user.EndLookup(lookup, out _, out _));        // nobody came for it
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(1001)]
    [InlineData(1400)]
    public void MessagesGoThroughASocket(int length)
    {
        var live = PageBuffer.Live;
        var bench = new ServiceBench();
        bench.AddWithAddress();
        var arrived = Signal();
        Assert.Equal(Status.Ok, bench.User().OpenUdp(0, 0, 0, arrived, out var endpoint, out var port));
        var socket = new UdpSocketProxy(endpoint);
        var data = Frames.Bytes(length);
        Assert.Equal(Status.WouldBlock, socket.Receive(out _, out _, out _, out _));
        bench.Arrive(Frames.Arp(1, StackBench.PeerCard, Peer, 0, Own), Frames.FromPeer(Frames.Ipv4(Peer, Own, 17, Frames.Udp(Peer, Own, 7, port, data))));
        Assert.Equal(Status.Ok, arrived.Poll(out _));
        bench.Sent();

        var buffer = PageBuffer.Allocate(1, out _).Detach();
        var status = socket.Receive(out _, out var from, out var fromPort, out var got);
        if (length > IUdpSocket.MaxShortBytes)
        {
            Assert.Equal(Status.NoSpace, status);
            Assert.Equal(Status.Ok, socket.ReceiveLong(buffer, out buffer, out _, out from, out fromPort, out var count));
            var pages = PageBuffer.Open(buffer, out _);
            got = new byte[count];
            pages.Read(0, got);
            buffer = pages.Detach();
        }

        Assert.Equal((PeerAddress.Low, (ushort)7), (from, fromPort));
        Assert.Equal(data, got);

        var filled = PageBuffer.Open(buffer, out _);
        filled.Write(0, data);
        Assert.Equal(Status.InvalidArgument, socket.SendLong(0, from, 7, 4097, filled.Detach(), out buffer));
        Assert.Equal(Status.Ok, socket.SendLong(0, from, 7, (uint)length, buffer, out buffer));
        var sent = Assert.Single(bench.Sent());
        Assert.Equal(data, Frames.UdpDataOf(sent, out _, out _, out _, out _));
        buffer.Close();
        Assert.Equal(Status.Ok, socket.Close());
        Assert.Equal(Status.PeerDied, socket.Send(0, from, 7, data.AsSpan(0, 1)));
        bench.Remove();
        bench.Driver.Stop();
        Assert.Equal(live, PageBuffer.Live);
    }

    [Fact]
    public void ASocketGoesWithItsOwner()
    {
        var bench = new ServiceBench();
        var arrived = Signal();
        Assert.Equal(Status.Ok, bench.User().OpenUdp(0, 0, 5000, arrived, out var socket, out _));
        bench.Work(6 * Second);
        Assert.Equal(Status.AlreadyExists, bench.User().OpenUdp(0, 0, 5000, Signal(), out _, out _));
        arrived.Close();
        bench.Work(6 * Second);
        Assert.Equal(Status.PeerDied, new UdpSocketProxy(socket).Receive(out _, out _, out _, out _));
        Assert.Equal(Status.Ok, bench.User().OpenUdp(0, 0, 5000, Signal(), out _, out _));
    }

    [Fact]
    public void ThereAreOnlySoManySockets()
    {
        var bench = new ServiceBench();
        var first = Signal();
        Assert.Equal(Status.Ok, bench.User().OpenUdp(0, 0, 0, first, out _, out _));
        for (var i = 1; i < 64; i++)
            Assert.Equal(Status.Ok, bench.User().OpenUdp(0, 0, 0, Signal(), out _, out _));
        Assert.Equal(Status.QuotaExceeded, bench.User().OpenUdp(0, 0, 0, Signal(), out _, out _));
        first.Close();
        bench.Work(6 * Second);
        Assert.Equal(Status.Ok, bench.User().OpenUdp(0, 0, 0, Signal(), out _, out _));
    }

    [Fact]
    public void AConnectionGoesThroughItsSockets()
    {
        var live = PageBuffer.Live;
        var bench = new ServiceBench();
        var user = bench.User();
        var (heard, changed, arrived) = (Signal(), Signal(), Signal());
        Assert.Equal(Status.Ok, user.ListenTcp(0, 0, 0, arrived, out var listenerEndpoint, out var port));
        var listener = new TcpListenerProxy(listenerEndpoint);
        Assert.Equal(Status.WouldBlock, listener.Accept(Signal(), out _));
        Assert.Equal(Status.Ok, user.OpenTcp(0, IpAddress.Loopback4.Low, port, changed, out var fromEndpoint));
        var from = new TcpSocketProxy(fromEndpoint);
        Assert.Equal(Status.Ok, from.GetState(out var state, out _, out _, out _, out _, out _, out _));
        Assert.Equal(TcpState.Opening, state);
        Assert.Equal(Status.WouldBlock, from.Receive(out _));
        bench.Work(1);
        bench.Work(1);
        Assert.Equal(Status.Ok, arrived.Poll(out _));
        Assert.Equal(Status.Ok, changed.Poll(out var bits));
        Assert.Equal(ITcpSocket.WritableBit, bits);
        Assert.Equal(Status.Ok, listener.Accept(heard, out var toEndpoint));
        var to = new TcpSocketProxy(toEndpoint);
        Assert.Equal(Status.Ok, from.GetState(out state, out _, out var own, out var ownPort, out _, out var low, out var theirPort));
        Assert.Equal((TcpState.Open, IpAddress.Loopback4.Low, IpAddress.Loopback4.Low, port), (state, own, low, theirPort));
        Assert.Equal(Status.Ok, to.GetState(out _, out _, out _, out _, out _, out _, out var seen));
        Assert.Equal(ownPort, seen);

        Assert.Equal(Status.WouldBlock, to.Receive(out _));
        var data = Frames.Bytes(100_000);
        var (sent, got) = (0, new List<byte>());
        var pages = PageBuffer.Allocate(16, out _);
        while (got.Count < data.Length)
        {
            var count = Math.Min(data.Length - sent, pages.Length);
            pages.Write(0, data.AsSpan(sent, count));
            Assert.Equal(Status.Ok, from.SendLong((uint)count, pages.Detach(), out var buffer, out var taken));
            sent += (int)taken;
            bench.Work(1);
            var status = to.ReceiveLong(buffer, out buffer, out var length);
            Assert.True(status is Status.Ok or Status.WouldBlock);
            pages = PageBuffer.Open(buffer, out _);
            var read = new byte[length];
            pages.Read(0, read);
            got.AddRange(read);
        }

        pages.Close();
        Assert.Equal(data, got);
        Assert.Equal(Status.Ok, heard.Poll(out bits));
        Assert.Equal(ITcpSocket.ReadableBit, bits & ITcpSocket.ReadableBit);

        Assert.Equal(Status.Ok, to.Send([1, 2], out var two));
        Assert.Equal(2u, two);
        Assert.Equal(Status.Ok, to.Finish());
        Assert.Equal(Status.InvalidArgument, to.Send([3], out _));
        bench.Work(1);
        Assert.Equal(Status.Ok, from.Receive(out var answer));
        Assert.Equal([1, 2], answer);
        Assert.Equal(Status.Ok, from.Receive(out answer));
        Assert.Empty(answer);                               // it has finished
        Assert.Equal(Status.Ok, from.Close());
        Assert.Equal(Status.PeerDied, from.Send([1], out _));
        bench.Work(1);
        bench.Work(61 * Second);
        Assert.Equal(Status.Ok, to.GetState(out state, out _, out _, out _, out _, out _, out _));
        Assert.Equal(TcpState.Finished, state);
        Assert.Equal(Status.Ok, to.Close());
        Assert.Equal(Status.Ok, listener.Close());
        Assert.Equal(live, PageBuffer.Live);
    }

    // The driver's session takes no frame that asks for something wrong, or that was not offered.
    [Theory]
    [InlineData(NetOffloads.None)]
    [InlineData(NetOffloads.SendChecksum)]
    [InlineData(NetOffloads.SendChecksum | NetOffloads.Segment4 | NetOffloads.Segment6)]
    public void TheDriverGetsWhatItsCardCanFinish(NetOffloads offloads)
    {
        var bench = new ServiceBench(offloads);
        bench.AddWithAddress();
        bench.Arrive(Frames.Arp(1, StackBench.PeerCard, Peer, 0, Own));
        bench.Sent();
        Assert.Equal(Status.Ok, bench.User().OpenTcp(0, PeerAddress.Low, 80, Signal(), out var endpoint));
        bench.Work(1);
        var frame = bench.NextSent(out var asked)!;
        var hasChecksum = offloads != NetOffloads.None;
        Assert.Equal(hasChecksum ? (NetFrameFlags.NeedsChecksum, 34, 16) : (NetFrameFlags.None, 0, 0), (asked.Flags, asked.ChecksumStart, asked.ChecksumOffset));
        var port = (ushort)((frame[34] << 8) | frame[35]);
        var first = ((uint)frame[38] << 24) | ((uint)frame[39] << 16) | ((uint)frame[40] << 8) | frame[41];
        bench.Arrive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 6, Frames.Tcp(Peer, Own, 80, port, 1, first + 1, TcpFlags.Synchronize | TcpFlags.Acknowledge, 65535, [], [2, 4, 5, 180]))));
        bench.Sent();
        var pages = PageBuffer.Allocate(16, out _);
        Assert.Equal(Status.Ok, new TcpSocketProxy(endpoint).SendLong(20_000, pages.Detach(), out var buffer, out _));
        buffer.Close();
        bench.Work(1);
        var lengths = new List<(int, int, NetFrameFlags)>();
        while (bench.NextSent(out asked) is { } sent)
            lengths.Add((sent.Length - 54, asked.SegmentBytes, asked.Flags));
        // Ten segments may go at first.
        if ((offloads & NetOffloads.Segment4) != 0)
            Assert.Equal([(14_600, 1460, NetFrameFlags.NeedsChecksum | NetFrameFlags.Segment4)], lengths);
        else
            Assert.Equal(Enumerable.Repeat((1460, 0, hasChecksum ? NetFrameFlags.NeedsChecksum : NetFrameFlags.None), 10), lengths);
        Assert.Equal(0UL, bench.Driver.Refused);
    }

    [Fact]
    public void AConnectionBreaksWithItsOwnerOrWhenItIsRefused()
    {
        var bench = new ServiceBench();
        var user = bench.User();
        var changed = Signal();
        Assert.Equal(Status.Ok, user.OpenTcp(0, IpAddress.Loopback4.Low, 9, changed, out var endpoint));
        bench.Work(1);
        bench.Work(1);
        Assert.Equal(Status.Ok, changed.Poll(out _));
        var socket = new TcpSocketProxy(endpoint);
        Assert.Equal(Status.PeerDied, socket.GetState(out var state, out _, out _, out _, out _, out _, out _));
        Assert.Equal((TcpState.Broken, Status.PeerDied, Status.PeerDied), (state, socket.Send([1], out _), socket.Receive(out _)));
        Assert.Equal(Status.NotFound, user.OpenTcp(0, PeerAddress.Low, 9, Signal(), out _));

        var (arrived, owner) = (Signal(), Signal());
        Assert.Equal(Status.Ok, user.ListenTcp(0, 0, 80, arrived, out var listener, out _));
        Assert.Equal(Status.AlreadyExists, user.ListenTcp(0, 0, 80, Signal(), out _, out _));
        Assert.Equal(Status.Ok, user.OpenTcp(0, IpAddress.Loopback4.Low, 80, owner, out _));
        bench.Work(1);
        bench.Work(1);
        Assert.Equal(Status.Ok, new TcpListenerProxy(listener).Accept(Signal(), out endpoint));
        owner.Close();
        arrived.Close();
        bench.Work(6 * Second);
        bench.Work(1);
        bench.Work(1);
        Assert.Equal(Status.Ok, new TcpSocketProxy(endpoint).Receive(out var none));     // what a program that ends had to say is said
        Assert.Empty(none);
        Assert.Equal(Status.Ok, user.ListenTcp(0, 0, 80, Signal(), out _, out _));
    }

    [Fact]
    public void ACardWhoseDriverHadNoRoomGoesOn()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        bench.Arrive(Frames.Arp(1, StackBench.PeerCard, Peer, 0, Own));
        bench.Sent();
        byte[] Ping(int number) => Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(8, 0, [0, 1, 0, (byte)number, .. Frames.Bytes(100)])));
        bench.Refuses = true;
        for (var i = 0; i < 20; i++)
        {
            bench.Arrive(Ping(i));
            Assert.Empty(bench.Sent());
        }

        Assert.NotEqual(0UL, bench.Driver.Dropped);         // it has no memory left for what arrives
        bench.Refuses = false;
        bench.Work();
        for (var i = 0; i < 20; i++)
        {
            bench.Arrive(Ping(i));
            Assert.Single(bench.Sent());
        }
    }

    [Fact]
    public void WhatDoesNotFitWaitsForTheDriver()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        bench.Arrive(Frames.Arp(1, StackBench.PeerCard, Peer, 0, Own));
        bench.Sent();
        for (var i = 0; i < 40; i++)                        // the driver takes none of them meanwhile
            bench.Arrive(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(8, 0, [0, 1, 0, (byte)i, .. Frames.Bytes(100)]))));
        var sent = bench.Sent().Length;
        bench.Work();
        Assert.Equal(40, sent + bench.Sent().Length);
    }

    [Fact]
    public void ManyFramesGoInFewBatchesAndNoneIsLost()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        bench.Arrive(Frames.Arp(1, StackBench.PeerCard, Peer, 0, Own));
        bench.Sent();
        for (var round = 0; round < 50; round++)
        {
            for (var i = 0; i < 300; i++)
                bench.Driver.Received(Frames.FromPeer(Frames.Ipv4(Peer, Own, 1, Frames.Icmp(8, 0, [0, 1, (byte)round, (byte)i, .. Frames.Bytes(100)]))));
            bench.Driver.EndReceiving();
            bench.Work();
            Assert.Equal(300, bench.Sent().Length);
            bench.Work();
        }

        Assert.Equal(0UL, bench.Driver.Dropped);
    }

    [Fact]
    public void ADriverThatIsGoneIsLeftAlone()
    {
        var bench = new ServiceBench();
        bench.AddWithAddress();
        bench.Driver.Stop();
        bench.Work();
        Assert.Equal(Status.Ok, bench.User().BeginPing(0, PeerAddress.Low, 1000, Signal(), out _));
        Assert.InRange(bench.Work(), bench.Now, ulong.MaxValue);          // it does not try again and again
        Assert.Empty(bench.Sent());
    }

    private static Notification Signal() => Notification.Create(out _);
}
