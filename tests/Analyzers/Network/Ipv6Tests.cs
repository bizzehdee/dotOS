using System.Net;
using DotKernel.Abi;
using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>IPv6, neighbour discovery and the addresses that an interface gives itself (#88).</summary>
public sealed class Ipv6Tests
{
    private const string Router = "fe80::1";
    private const string Peer = "2001:db8:1::20";
    private const string AllNodes = "ff02::1";
    private const ulong RouterCard = 0x0A0B0C005452;
    private const ulong PeerCard = StackBench.PeerCard;
    private const ulong Second = StackBench.Second;
    private const uint Day = 86400;
    private const byte TestProtocol = 253;

    [Fact]
    public void AnAddressForTheCableIsTriedAnnouncedAndUsed()
    {
        var bench = Begin();
        var sent = bench.PassUntilSent(Second);
        var report = Frames.DataOf6(sent[0], out var source, out var destination, out _, out var hopLimit);
        Assert.Equal((143, "::", "ff02::16", 1, 4), (report[0], source, destination, hopLimit, report[8]));
        var probe = Frames.DataOf6(sent[1], out source, out destination, out _, out hopLimit);
        var target = new IPAddress(probe[8..24]).ToString();
        Assert.Equal((135, "::", 255, 24), (probe[0], source, hopLimit, probe.Length));
        Assert.StartsWith("fe80::", target);
        Assert.Equal(destination, new IPAddress(report[12..28]).ToString());
        Assert.False(bench.Card.Has(StackBench.Ip(target)));

        sent = bench.PassUntilSent(Second);
        Assert.True(bench.Card.Has(StackBench.Ip(target)));
        var solicitation = Frames.DataOf6(sent[^1], out source, out destination, out _, out hopLimit);
        Assert.Equal((133, target, "ff02::2", 255), (solicitation[0], source, destination, hopLimit));
        // Twice more, and then it is known that there is no router.
        bench.Pass(60 * Second);
        Assert.Equal(2, bench.Sent().Count(frame => frame[20] == 58 && frame[54] == 133));
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void AnAddressTellsNothingOfTheCardAndStaysTheSame()
    {
        var first = CableAddress(Settled());
        Assert.Equal(first, CableAddress(Settled(seed: 99)));
        var card = new IPAddress(Frames.Ip(first)[8..].Concat(new byte[8]).ToArray()).ToString();
        Assert.DoesNotContain("ff:fe", card);
        var identifier = new InterfaceIdentifier(StackBench.Secret);
        Assert.NotEqual(identifier.Stable(1, StackBench.OwnCard, 0), identifier.Stable(2, StackBench.OwnCard, 0));
        Assert.NotEqual(identifier.Stable(1, StackBench.OwnCard, 0), new InterfaceIdentifier(new byte[32]).Stable(1, StackBench.OwnCard, 0));
    }

    [Theory]
    [InlineData(true)]                                      // it says that it has the address
    [InlineData(false)]                                     // it tries it too
    public void AnotherAddressIsTriedWhenOneIsTaken(bool isAnswer)
    {
        var bench = Begin();
        var tried = new HashSet<string>();
        for (var i = 0; i < 3; i++)
        {
            var probe = Frames.DataOf6(bench.PassUntilSent(Second)[^1], out _, out var group, out _, out _);
            var target = new IPAddress(probe[8..24]).ToString();
            Assert.True(tried.Add(target));
            bench.Receive(Frames.FromPeer6(isAnswer
                ? Frames.Ipv6(target, AllNodes, 58, Frames.Icmp6(target, AllNodes, 136, 0, [0x20, 0, 0, 0, .. Frames.Ip(target), 2, 1, .. Frames.Card(PeerCard)]), 255)
                : Frames.Ipv6("::", group, 58, Frames.Icmp6("::", group, 135, 0, [0, 0, 0, 0, .. Frames.Ip(target)]), 255)));
            // The next is probed at once.
            if (i < 2)
                Assert.NotEmpty(bench.Card.Addresses);
        }

        Assert.Empty(bench.Card.Addresses);                 // somebody does not want this machine here
        bench.Pass(60 * Second);
        Assert.Empty(bench.Card.Addresses);
    }

    [Fact]
    public void ARouterGivesAStableAndATemporaryAddress()
    {
        var bench = WithRouter();
        var own = GlobalAddresses(bench);
        Assert.Equal(2, own.Length);
        Assert.Single(own, each => each.IsTemporary);
        var stable = own.Single(each => !each.IsTemporary);
        Assert.Equal(new InterfaceIdentifier(StackBench.Secret).Stable(StackBench.Ip(Peer).High, StackBench.OwnCard, 0), stable.Address.Low);
        Assert.Equal(StackBench.Ip(Router), bench.Stack.Routes.Find(StackBench.Ip("2001:db8:9::1"))!.Gateway);
        Assert.True(bench.Stack.Routes.Find(StackBench.Ip(Peer))!.Gateway.IsUnspecified);
        // Connections go out from the temporary one.
        Assert.True(bench.Stack.Ipv6.TryFindSource(StackBench.Ip("2001:db8:9::1"), out var source));
        Assert.Equal(own.Single(each => each.IsTemporary).Address, source);
        Assert.True(bench.Stack.Ipv6.TryFindSource(StackBench.Ip(Router), out source));
        Assert.True(source.IsLinkLocal);
    }

    [Fact]
    public void TemporaryAddressesFollowEachOtherForWeeks()
    {
        var bench = WithRouter();
        var seen = new HashSet<ulong>();
        for (var hour = 0; hour < 14 * 24; hour++)
        {
            Advertise(bench);
            bench.Pass(3600 * Second);
            bench.Sent();
            var temporary = GlobalAddresses(bench).Where(each => each.IsTemporary).ToArray();
            Assert.InRange(temporary.Length, 1, 4);
            Assert.Contains(temporary, each => each.State == AddressState.Preferred);
            foreach (var each in temporary)
                seen.Add(each.Address.Low);
            Assert.Single(GlobalAddresses(bench), each => !each.IsTemporary);
        }

        Assert.InRange(seen.Count, 14, 25);
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void AStrangerCannotTakeAnAddressAwayAtOnce()
    {
        var bench = WithRouter();
        Advertise(bench, valid: 1, preferred: 0);
        bench.Pass(3600 * Second);
        Assert.Contains(GlobalAddresses(bench), each => !each.IsTemporary && each.State == AddressState.Deprecated);
        bench.Pass(3601 * Second);
        Assert.Empty(GlobalAddresses(bench));
    }

    [Fact]
    public void ARouterNamesServersForAWhile()
    {
        var bench = WithRouter();
        void Name(uint seconds, params string[] servers) => bench.Receive(Frames.FromPeer6(Frames.Ipv6(Router, AllNodes, 58, Frames.Icmp6(Router, AllNodes, 134, 0,
            [64, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 25, (byte)(1 + (2 * servers.Length)), 0, 0, .. Be32(seconds), .. servers.SelectMany(Frames.Ip)]), 255), RouterCard));
        IpAddress[] Known() => [.. bench.Stack.Servers.All.Select(server => server.Address)];
        Name(600, Router, "::1", "ff02::1", "::ffff:192.0.2.1", "2001:db8:1::53");
        Assert.Equal([StackBench.Ip(Router), StackBench.Ip("2001:db8:1::53")], Known());
        var changes = bench.Stack.Changes;
        Name(1200, "2001:db8:1::53");
        Assert.Equal(changes, bench.Stack.Changes);
        Name(1200, "2001:db8:1::54", "2001:db8:1::55");     // three at the most
        Assert.Equal([StackBench.Ip(Router), StackBench.Ip("2001:db8:1::53"), StackBench.Ip("2001:db8:1::54")], Known());
        bench.Pass(600 * Second);
        Assert.Equal([StackBench.Ip("2001:db8:1::53"), StackBench.Ip("2001:db8:1::54")], Known());
        Name(0, "2001:db8:1::53");
        Assert.Equal([StackBench.Ip("2001:db8:1::54")], Known());
        Name(1200);                                         // none in it
        bench.Stack.SetLink(bench.Card, false, bench.Now);
        Assert.Empty(Known());
    }

    [Fact]
    public void WithoutNewsFromTheRouterEverythingEnds()
    {
        var bench = WithRouter();
        bench.Pass(1801 * Second);
        Assert.Null(bench.Stack.Routes.Find(StackBench.Ip("2001:db8:9::1")));
        Assert.NotNull(bench.Stack.Routes.Find(StackBench.Ip(Peer)));
        bench.Pass(8 * Day * Second);
        Assert.Empty(GlobalAddresses(bench));
        Assert.Null(bench.Stack.Routes.Find(StackBench.Ip(Peer)));
    }

    [Theory]
    [InlineData("source")]                                  // not of the cable
    [InlineData("hops")]                                    // came through a router
    [InlineData("card")]                                    // names another card
    [InlineData("option")]                                  // has no length
    [InlineData("prefix")]                                  // is the cable's own
    [InlineData("times")]                                   // preferred for longer than it is valid
    [InlineData("length")]
    public void AnAdvertisementThatMakesNoSenseGivesNoAddress(string what)
    {
        var bench = Settled();
        var source = what == "source" ? "2001:db8:1::1" : Router;
        byte[] options = [.. LinkOption(what == "card" ? PeerCard : RouterCard), .. PrefixOption(what == "prefix" ? "fe80::" : "2001:db8:1::", what == "length" ? (byte)65 : (byte)64, 100, what == "times" ? 101u : 100u)];
        if (what == "option")
            options[^31] = 0;
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(source, AllNodes, 58, Frames.Icmp6(source, AllNodes, 134, 0, [64, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. options]), what == "hops" ? (byte)254 : (byte)255), RouterCard));
        bench.Pass(5 * Second);
        Assert.Empty(GlobalAddresses(bench));
    }

    [Fact]
    public void AStrangerCannotFillTheTables()
    {
        var bench = Settled();
        for (var i = 0; i < 1000; i++)
            Advertise(bench, prefix: $"2001:db8:{i + 1:x}::", router: $"fe80::{i + 1:x}");
        bench.Pass(5 * Second);
        Assert.InRange(bench.Card.Addresses.Count, 2, 20);
        Assert.InRange(bench.Stack.Routes.All.Count, 2, 16);
        Assert.InRange(bench.Card.Neighbours6.Count, 2, 256);
    }

    [Fact]
    public void AnEchoIsAnsweredThroughANeighbourThatIsAskedFor()
    {
        var bench = WithRouter();
        var own = Stable(bench);
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, own, 58, Frames.Icmp6(Peer, own, 128, 0, [1, 2, 3, 4, .. Frames.Bytes(100)]))));
        var question = Frames.DataOf6(Assert.Single(bench.Sent()), out _, out var group, out _, out _);
        Assert.Equal((135, "ff02::1:ff00:20", Peer), (question[0], group, new IPAddress(question[8..24]).ToString()));
        Assert.Equal(LinkOption(StackBench.OwnCard), question[24..]);
        bench.Receive(NeighbourAnswer(own));
        var answer = Frames.DataOf6(Assert.Single(bench.Sent()), out var source, out var destination, out _, out _);
        Assert.Equal((own, Peer), (source, destination));
        Assert.Equal(Frames.Icmp6(own, Peer, 129, 0, [1, 2, 3, 4, .. Frames.Bytes(100)]), answer);
    }

    [Fact]
    public void AQuestionForItsAddressIsAnswered()
    {
        var bench = WithRouter();
        var own = Stable(bench);
        var group = SolicitedNode(own);
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, group, 58, Frames.Icmp6(Peer, group, 135, 0, [0, 0, 0, 0, .. Frames.Ip(own), .. LinkOption(PeerCard)]), 255)));
        var frame = Assert.Single(bench.Sent());
        var answer = Frames.DataOf6(frame, out var source, out var destination, out _, out var hopLimit);
        Assert.Equal((own, Peer, 255, PeerCard), (source, destination, hopLimit, Frames.To(frame)));
        Assert.Equal(Frames.Icmp6(own, Peer, 136, 0, [0x60, 0, 0, 0, .. Frames.Ip(own), .. AnswerOption(StackBench.OwnCard)]), answer);
        // To somebody who tries the address: everybody is told.
        bench.Receive(Frames.FromPeer6(Frames.Ipv6("::", group, 58, Frames.Icmp6("::", group, 135, 0, [0, 0, 0, 0, .. Frames.Ip(own)]), 255)));
        answer = Frames.DataOf6(Assert.Single(bench.Sent()), out _, out destination, out _, out _);
        Assert.Equal((AllNodes, 0x20), (destination, answer[4]));
    }

    [Theory]
    [InlineData("::ffff:192.0.2.1")]
    [InlineData("::1")]
    [InlineData("ff02::1")]
    public void AMadeUpSourceIsDropped(string source)
    {
        var bench = WithRouter();
        var seen = Listen(bench);
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(source, Stable(bench), TestProtocol, [1])));
        Assert.Empty(seen);
    }

    [Fact]
    public void HeadersInFrontAreReadAsTheyShould()
    {
        var bench = WithRouter();
        var own = Stable(bench);
        var seen = Listen(bench);
        Introduce(bench, own);
        void Send(byte next, params byte[] data) => bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, own, next, data)));

        Send(0, [60, 0, 1, 4, 0, 0, 0, 0, TestProtocol, 0, 5, 2, 0, 0, 1, 0, 42]);               // for the way, then for the destination
        Assert.Equal([42], Assert.Single(seen));
        Send(43, [TestProtocol, 0, 0, 0, 0, 0, 0, 0, 43]);                                      // a route with nothing left
        Assert.Equal(2, seen.Count);
        Send(43, [TestProtocol, 2, 0, 1, 0, 0, 0, 0, .. Frames.Ip(Peer), 44]);                  // one that goes on from here
        Send(60, [0, 0, 1, 4, 0, 0, 0, 0, TestProtocol, 0, 1, 4, 0, 0, 0, 0, 45]);              // for the way, but not at the front
        Send(60, [TestProtocol, 0, 0x45, 4, 0, 0, 0, 0, 46]);                                   // unknown: drop it
        Send(60, [TestProtocol, 5, 1, 4, 0, 0, 0, 0, 47]);                                      // longer than the packet
        Assert.Equal(2, seen.Count);
        Assert.Empty(bench.Sent());
        Send(60, [TestProtocol, 0, 1, 0, 0x85, 2, 0, 0, 48]);                                   // unknown: say so
        var error = Frames.DataOf6(Assert.Single(bench.Sent()), out _, out _, out _, out _);
        Assert.Equal((4, 2, 44), (error[0], error[1], error[7]));
        Send(200, 1);                                                                           // nobody knows what this is
        error = Frames.DataOf6(Assert.Single(bench.Sent()), out _, out _, out _, out _);
        Assert.Equal((4, 1, 6), (error[0], error[1], error[7]));
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void FragmentsArePutTogetherAndMade()
    {
        var bench = WithRouter();
        var own = Stable(bench);
        var seen = Listen(bench);
        Introduce(bench, own);
        var data = Frames.Bytes(3000);
        foreach (var at in new[] { 2464, 0, 1232 })
            bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, own, 44, Fragment(data, at, Math.Min(1232, 3000 - at)))));
        Assert.Equal(data, Assert.Single(seen));
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, own, 44, Fragment(data, 0, 3000 - 1600))));      // two that overlap
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, own, 44, Fragment(data, 1392, 1608))));
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, own, 44, Fragment(data, 1400, 1600))));
        Assert.Single(seen);

        Assert.True(bench.Stack.Ipv6.Send(TestProtocol, StackBench.Ip(own), StackBench.Ip(Peer), data.AsSpan(0, 10), data.AsSpan(10)));
        var parts = bench.Sent();
        Assert.Equal([0, 1448, 2896], parts.Select(part => ((part[56] << 8) | part[57]) & ~7));
        Assert.Equal([1, 1, 0], parts.Select(part => part[57] & 1));
        Assert.Equal(data, parts.SelectMany(part => part[62..]));
    }

    [Fact]
    public void AShorterPathIsLearntOnlyFromWhoSawThePacket()
    {
        var bench = WithRouter();
        var own = Stable(bench);
        Introduce(bench, own);
        ushort port = 5000;
        Assert.Equal(Status.Ok, bench.Stack.Udp.Open(IpAddress.Any6, ref port, new UdpInbox(() => { })));
        void TooBig(ushort from, uint mtu) => bench.Receive(Frames.FromPeer6(Frames.Ipv6(Router, own, 58,
            Frames.Icmp6(Router, own, 2, 0, [0, 0, (byte)(mtu >> 8), (byte)mtu, .. Frames.Ipv6(own, Peer, 17, Frames.Udp6(own, Peer, from, 7, Frames.Bytes(1000)))]))));
        int Longest()
        {
            bench.Stack.Udp.Send(StackBench.Ip(own), port, StackBench.Ip(Peer), 7, new byte[1440]);
            return bench.Sent().Max(frame => frame.Length - 14);
        }

        TooBig(4999, 1300);
        Assert.Equal(1488, Longest());
        TooBig(5000, 1300);
        Assert.InRange(Longest(), 1280, 1300);
        TooBig(5000, 100);
        Assert.InRange(Longest(), 1240, 1280);              // never less than every way allows
        bench.Pass(601 * Second);
        bench.Receive(NeighbourAnswer(own));
        bench.Sent();
        Assert.Equal(1488, Longest());
    }

    [Theory]
    [InlineData(1400u, 1400)]
    [InlineData(1279u, 1500)]
    [InlineData(9000u, 1500)]
    public void ARouterCanMakePacketsShorter(uint said, int expected)
    {
        var bench = WithRouter();
        Advertise(bench, mtu: said);
        Assert.Equal(expected, bench.Card.Mtu6);
    }

    [Fact]
    public void UdpAndPingsGoOverIpv6Too()
    {
        var bench = WithRouter();
        var own = Stable(bench);
        ushort port = 5000;
        var inbox = new UdpInbox(() => { });
        Assert.Equal(Status.Ok, bench.Stack.Udp.Open(IpAddress.Any6, ref port, inbox));
        var message = Frames.Udp6(Peer, own, 7, 5000, [1, 2, 3]);
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, own, 17, message)));
        Assert.Equal([1, 2, 3], inbox.Next!.Data.ToArray());
        inbox.RemoveNext();
        message[6] = message[7] = 0;                        // no checksum, which only IPv4 allows
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, own, 17, message)));
        Assert.Null(inbox.Next);

        var ping = bench.Stack.BeginPing(StackBench.Ip(Peer), Second, bench.Now, out _)!;
        Introduce(bench, own, out var sent);
        var echo = Frames.DataOf6(sent[^1], out var source, out _, out _, out _);
        Assert.NotEqual(own, source);                       // from the temporary one
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(Peer, source, 58, Frames.Icmp6(Peer, source, 129, 0, echo[4..]))));
        Assert.Equal(PingState.Answered, ping.State);
        ping = bench.Stack.BeginPing(IpAddress.Loopback6, Second, bench.Now, out _)!;
        bench.Pass(0);
        Assert.Equal(PingState.Answered, ping.State);
    }

    [Fact]
    public void ARouterThatAsksIsToldTheGroups()
    {
        var bench = WithRouter();
        bench.Receive(Frames.FromPeer6(Frames.Ipv6(Router, AllNodes, 58, Frames.Icmp6(Router, AllNodes, 130, 0, [3, 0xE8, 0, 0, .. new byte[16], 2, 125, 0, 0]), 1), RouterCard));
        Assert.Empty(bench.Sent());
        var report = Frames.DataOf6(Assert.Single(bench.PassUntilSent(Second)), out var source, out _, out _, out _);
        Assert.Equal((143, 3, CableAddress(bench)), (report[0], report[7], source));
        var groups = Enumerable.Range(0, 3).Select(i => new IPAddress(report[(12 + (i * 20))..(28 + (i * 20))]).ToString()).Order();
        Assert.Equal(bench.Card.Addresses.Where(own => !own.Address.IsV4).Select(own => Text(own.Address.SolicitedNode)).Order(), groups);
    }

    [Fact]
    public void NothingIsLeftWithoutALink()
    {
        var bench = WithRouter();
        bench.Stack.BeginPing(StackBench.Ip(Peer), Second, bench.Now, out _);
        bench.Stack.SetLink(bench.Card, false, bench.Now);
        Assert.Empty(bench.Card.Addresses);
        Assert.Empty(bench.Stack.Routes.All);
        bench.Pass(60 * Second);
        bench.Sent();
        Assert.Equal(StackState.Never, bench.Stack.NextDeadline());
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void DamagedFramesDoNoHarm()
    {
        var bench = WithRouter();
        var own = Stable(bench);
        Listen(bench);
        Introduce(bench, own);
        var random = new Random(88);
        var group = SolicitedNode(own);
        byte[][] good =
        [
            Advertisement(1800, "2001:db8:1::", Router, Day, Day, 1400),
            NeighbourAnswer(own),
            Frames.FromPeer6(Frames.Ipv6(Peer, group, 58, Frames.Icmp6(Peer, group, 135, 0, [0, 0, 0, 0, .. Frames.Ip(own), .. LinkOption(PeerCard)]), 255)),
            Frames.FromPeer6(Frames.Ipv6(Peer, own, 44, Fragment(Frames.Bytes(400), 0, 200))),
            Frames.FromPeer6(Frames.Ipv6(Peer, own, 44, Fragment(Frames.Bytes(400), 200, 200))),
            Frames.FromPeer6(Frames.Ipv6(Peer, own, 0, [60, 0, 1, 4, 0, 0, 0, 0, 43, 0, 5, 2, 0, 0, 1, 0, TestProtocol, 0, 0, 0, 0, 0, 0, 0, 42])),
            Frames.FromPeer6(Frames.Ipv6(Router, own, 58, Frames.Icmp6(Router, own, 2, 0, [0, 0, 5, 0x14, .. Frames.Ipv6(own, Peer, 44, Fragment(Frames.Bytes(100), 0, 96))]))),
            Frames.FromPeer6(Frames.Ipv6(Router, AllNodes, 58, Frames.Icmp6(Router, AllNodes, 130, 0, [3, 0xE8, 0, 0, .. new byte[16], 2, 125, 0, 0]), 1)),
        ];
        for (var i = 0; i < 200_000; i++)
        {
            var frame = (byte[])good[random.Next(good.Length)].Clone();
            for (var n = random.Next(4); n >= 0; n--)
                frame[random.Next(random.Next(4) == 0 ? 14 : 54, frame.Length)] = (byte)random.Next(256);
            // A right checksum, or most would get no further.
            if (frame[20] == 58 && random.Next(8) != 0)
            {
                var (source, destination) = (new IPAddress(frame[22..38]).ToString(), new IPAddress(frame[38..54]).ToString());
                Frames.Icmp6(source, destination, frame[54], frame[55], frame[58..]).CopyTo(frame, 54);
            }

            bench.Receive(random.Next(8) == 0 ? frame[..random.Next(frame.Length)] : frame);
            if (i % 1000 == 0)
            {
                bench.Pass(Second);
                bench.Sent();
            }
        }

        Assert.InRange(bench.Stack.Routes.All.Count, 0, 16);
        Assert.InRange(bench.Card.Addresses.Count, 0, 40);
        bench.Pass(200 * Second);
        Assert.Equal(0, bench.Lost);
    }

    private static StackBench Begin(int seed = 1)
    {
        var bench = new StackBench(hasAddress: false, seed);
        bench.Stack.ConfigureIpv6(bench.Card, bench.Now);
        return bench;
    }

    private static StackBench Settled(int seed = 1)
    {
        var bench = Begin(seed);
        bench.Pass(3 * Second);
        bench.Sent();
        return bench;
    }

    private static StackBench WithRouter()
    {
        var bench = Settled();
        Advertise(bench);
        bench.Pass(2 * Second);
        bench.Sent();
        return bench;
    }

    private static void Advertise(StackBench bench, uint valid = 7 * Day, uint preferred = 7 * Day, uint mtu = 1500, string prefix = "2001:db8:1::", string router = Router) =>
        bench.Receive(Advertisement(1800, prefix, router, valid, preferred, mtu));

    private static byte[] Advertisement(ushort lifetime, string prefix, string router, uint valid, uint preferred, uint mtu) =>
        Frames.FromPeer6(Frames.Ipv6(router, AllNodes, 58, Frames.Icmp6(router, AllNodes, 134, 0,
            [64, 0, (byte)(lifetime >> 8), (byte)lifetime, 0, 0, 0, 0, 0, 0, 0, 0, .. LinkOption(RouterCard), 5, 1, 0, 0, .. Be32(mtu), .. PrefixOption(prefix, 64, valid, preferred)]), 255), RouterCard);

    private static byte[] PrefixOption(string prefix, byte length, uint valid, uint preferred) => [3, 4, length, 0xC0, .. Be32(valid), .. Be32(preferred), 0, 0, 0, 0, .. Frames.Ip(prefix)];

    private static byte[] LinkOption(ulong card) => [1, 1, .. Frames.Card(card)];

    private static byte[] AnswerOption(ulong card) => [2, 1, .. Frames.Card(card)];

    private static byte[] Be32(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] NeighbourAnswer(string own) =>
        Frames.FromPeer6(Frames.Ipv6(Peer, own, 58, Frames.Icmp6(Peer, own, 136, 0, [0x60, 0, 0, 0, .. Frames.Ip(Peer), .. AnswerOption(PeerCard)]), 255));

    private static byte[] Fragment(byte[] data, int at, int length)
    {
        var field = at | (at + length < data.Length ? 1 : 0);
        return [TestProtocol, 0, (byte)(field >> 8), (byte)field, 0, 0, 0, 9, .. data[at..(at + length)]];
    }

    private static void Introduce(StackBench bench, string own) => Introduce(bench, own, out _);

    // The peer becomes a neighbour that is known.
    private static void Introduce(StackBench bench, string own, out byte[][] sent)
    {
        if (bench.Sent().Length == 0)
            bench.Stack.EndPing(bench.Stack.BeginPing(StackBench.Ip(Peer), 1, bench.Now, out _)!);
        bench.Receive(NeighbourAnswer(own));
        sent = bench.Sent();
    }

    private static InterfaceAddress[] GlobalAddresses(StackBench bench) => [.. bench.Card.Addresses.Where(own => !own.Address.IsV4 && !own.Address.IsLinkLocal)];

    private static string Stable(StackBench bench) => Text(GlobalAddresses(bench).Single(own => !own.IsTemporary).Address);

    private static string CableAddress(StackBench bench) => Text(bench.Card.Addresses.Single(own => own.Address.IsLinkLocal).Address);

    private static string SolicitedNode(string address) => Text(StackBench.Ip(address).SolicitedNode);

    private static string Text(IpAddress address)
    {
        var bytes = new byte[16];
        address.WriteV6(bytes);
        return new IPAddress(bytes).ToString();
    }

    private static List<byte[]> Listen(StackBench bench)
    {
        var listener = new Listener();
        bench.Stack.Ipv6.Register(TestProtocol, listener);
        return listener.Received;
    }

    private sealed class Listener : ITransport
    {
        public List<byte[]> Received { get; } = [];

        public void Receive(in Datagram datagram) => Received.Add(datagram.Data.ToArray());

        public bool Failed(IpAddress source, IpAddress destination, IpFailure failure, int mtu, ReadOnlySpan<byte> data) => false;
    }
}
