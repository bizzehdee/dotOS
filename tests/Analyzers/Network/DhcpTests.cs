using System.Buffers.Binary;
using System.Net;
using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>The DHCP client (#88) against a server that the test plays, for days of the test's clock.</summary>
public sealed class DhcpTests
{
    private const string Server = "192.0.2.1";
    private const string Given = "192.0.2.77";
    private const ulong Second = StackBench.Second;
    private const uint Hour = 3600;
    private const byte Discover = 1;
    private const byte Offer = 2;
    private const byte Request = 3;
    private const byte Decline = 4;
    private const byte Ack = 5;
    private const byte Nak = 6;
    private const byte Release = 7;

    [Fact]
    public void AnAddressIsAskedForCheckedAndUsed()
    {
        var bench = Begin();
        var discover = Assert.Single(bench.Sent());
        Assert.Equal(Frames.Everybody, Frames.To(discover));
        var asked = Read(discover);
        Assert.Equal((Discover, "0.0.0.0", "255.255.255.255"), (asked.Kind, asked.From, asked.To));
        Assert.True(asked.WantsBroadcast);
        Answer(bench, asked, Offer);

        var request = Read(Assert.Single(bench.Sent()));
        Assert.Equal((Request, Given, Server, "0.0.0.0"), (request.Kind, request.Requested, request.ServerId, request.Client));
        Assert.Equal(asked.Transaction, request.Transaction);
        Answer(bench, request, Ack);

        Assert.Equal(Frames.Arp(1, StackBench.OwnCard, "0.0.0.0", 0, Given), Assert.Single(bench.Sent()));
        Assert.Empty(bench.Card.Addresses);                 // not before it is known to be free
        bench.Pass(Second);
        Assert.Equal([Frames.Arp(1, StackBench.OwnCard, "0.0.0.0", 0, Given), Frames.Arp(1, StackBench.OwnCard, Given, 0, Given)], bench.Sent());
        Assert.Equal(StackBench.Ip(Given), Assert.Single(bench.Card.Addresses).Address);
        Assert.Equal(StackBench.Ip(Server), bench.Stack.Routes.Find(StackBench.Ip("8.8.8.8"))!.Gateway);
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void WithoutAServerItAsksLessAndLessOften()
    {
        var bench = Begin();
        bench.Sent();
        var last = bench.Now;
        foreach (var wait in new[] { 4, 8, 16, 32, 64, 64, 64 })
        {
            Assert.Equal(Discover, Read(Assert.Single(bench.PassUntilSent(100 * Second))).Kind);
            Assert.InRange((bench.Now - last) / 1e9, wait - 1, wait + 1);
            last = bench.Now;
        }
    }

    [Fact]
    public void AnAddressThatSomebodyHasIsDeclined()
    {
        var bench = Begin();
        Answer(bench, Read(Assert.Single(bench.Sent())), Offer);
        Answer(bench, Read(Assert.Single(bench.Sent())), Ack);
        bench.Sent();
        bench.Receive(Frames.Arp(2, StackBench.PeerCard, Given, StackBench.OwnCard, "0.0.0.0"));
        var decline = Read(Assert.Single(bench.PassUntilSent(Second)));
        Assert.Equal((Decline, Given, Server), (decline.Kind, decline.Requested, decline.ServerId));
        Assert.Empty(bench.Card.Addresses);
        var before = bench.Now;
        Assert.Equal(Discover, Read(Assert.Single(bench.PassUntilSent(60 * Second))).Kind);
        Assert.Equal(10 * Second, bench.Now - before);
    }

    [Fact]
    public void ALeaseIsRenewedForDays()
    {
        var bench = Bound(Hour);
        for (var i = 0; i < 100; i++)
        {
            var before = bench.Now;
            // The server is asked for its hardware address, before a renewal or some time after the last.
            var sent = bench.PassUntilSent(Hour * Second);
            while (Frames.TypeOf(sent[^1]) == 0x0806)
            {
                bench.Introduce(Server, StackBench.PeerCard);
                sent = bench.Sent();
                sent = sent.Length != 0 ? sent : bench.PassUntilSent(Hour * Second);
            }

            var renewal = Read(Assert.Single(sent));
            Assert.Equal((Request, Given, Server, Given, "0.0.0.0"), (renewal.Kind, renewal.From, renewal.To, renewal.Client, renewal.ServerId));
            Assert.InRange((bench.Now - before) / 1e9, Hour * 0.45, Hour * 0.5);
            Answer(bench, renewal, Ack, lease: Hour);
            Assert.Single(bench.Card.Addresses);
        }
    }

    [Fact]
    public void WithoutAnAnswerEveryServerIsAskedAndThenTheAddressIsGivenUp()
    {
        var bench = Bound(Hour);
        var start = bench.Now;
        var everybody = 0;
        while (bench.Card.Addresses.Count != 0)
        {
            foreach (var frame in bench.PassUntilSent(Hour * Second).Where(frame => Frames.TypeOf(frame) == 0x0800))
            {
                var message = Read(frame);
                if (message.Kind == Request)
                {
                    Assert.Equal("255.255.255.255", message.To);         // the server does not even answer ARP
                    Assert.True(bench.Now - start >= (Hour * 7 / 8 * Second) - (2 * Second));
                    everybody++;
                }
            }
        }

        Assert.InRange(everybody, 2, 8);
        Assert.InRange((bench.Now - start) / 1e9, Hour - 3, Hour);
        Assert.Empty(bench.Stack.Routes.All);
    }

    [Fact]
    public void AnotherServerCanExtendTheLease()
    {
        var bench = Bound(Hour);
        while (true)
        {
            var frame = bench.PassUntilSent(Hour * Second)[^1];
            if (Frames.TypeOf(frame) != 0x0800)
                continue;
            Answer(bench, Read(frame), Ack, server: "192.0.2.2", lease: Hour);
            break;
        }

        bench.Pass(Hour * Second / 4);
        Assert.Single(bench.Card.Addresses);
    }

    [Fact]
    public void ARefusedRenewalStartsAgain()
    {
        var bench = Bound(Hour);
        bench.PassUntilSent(Hour * Second);
        bench.Introduce(Server, StackBench.PeerCard);
        Answer(bench, Read(Assert.Single(bench.Sent())), Nak);
        Assert.Empty(bench.Card.Addresses);
        Assert.Equal(Discover, Read(Assert.Single(bench.Sent())).Kind);
    }

    [Theory]
    [InlineData("lease", "59")]
    [InlineData("mask", "255.0.255.0")]
    [InlineData("mask", "0.0.0.0")]
    [InlineData("mask", "")]
    [InlineData("server", "")]
    [InlineData("server", "255.255.255.255")]
    [InlineData("address", "127.0.0.1")]
    [InlineData("address", "0.0.0.0")]
    [InlineData("address", "224.0.0.5")]
    [InlineData("address", "192.0.2.255")]
    [InlineData("address", "192.0.2.0")]
    [InlineData("transaction", "")]
    [InlineData("card", "")]
    public void AnOfferThatMakesNoSenseIsIgnored(string field, string value)
    {
        var bench = Begin();
        var asked = Read(Assert.Single(bench.Sent()));
        Answer(bench, field == "transaction" ? asked with { Transaction = asked.Transaction + 1 } : asked, Offer, field == "server" ? value : Server,
            field == "lease" ? uint.Parse(value) : Hour, field == "mask" ? value : "255.255.255.0", field == "address" ? value : Given, isForAnother: field == "card");
        Assert.Empty(bench.Sent());
        Answer(bench, asked, Offer);
        Assert.Single(bench.Sent());                        // it still waits for a better one
    }

    [Fact]
    public void AnotherServerCannotAnswerTheRequest()
    {
        var bench = Begin();
        Answer(bench, Read(Assert.Single(bench.Sent())), Offer);
        var request = Read(Assert.Single(bench.Sent()));
        Answer(bench, request, Ack, server: "192.0.2.66");
        Answer(bench, request, Nak, server: "192.0.2.66");
        Answer(bench, request, Ack, address: "192.0.2.78");
        Assert.Empty(bench.Sent());
        Answer(bench, request, Ack);
        Assert.Single(bench.Sent());
    }

    [Fact]
    public void ARequestWithoutAnswerStartsAgain()
    {
        var bench = Begin();
        Answer(bench, Read(Assert.Single(bench.Sent())), Offer);
        var kinds = new List<byte> { Read(Assert.Single(bench.Sent())).Kind };
        for (var i = 0; i < 4; i++)
            kinds.Add(Read(Assert.Single(bench.PassUntilSent(100 * Second))).Kind);
        Assert.Equal([Request, Request, Request, Request, Discover], kinds);
    }

    [Fact]
    public void AGatewayBeyondTheCableIsLeftOut()
    {
        var bench = Begin();
        Answer(bench, Read(Assert.Single(bench.Sent())), Offer);
        Answer(bench, Read(Assert.Single(bench.Sent())), Ack, gateway: "198.51.100.1");
        bench.Pass(Second);
        Assert.Single(bench.Card.Addresses);
        Assert.Null(bench.Stack.Routes.Find(StackBench.Ip("8.8.8.8")));
    }

    [Fact]
    public void ALeaseForEverIsNotRenewed()
    {
        var bench = Bound(uint.MaxValue);
        Assert.Equal(StackState.Never, bench.Stack.NextDeadline());
    }

    [Fact]
    public void WithoutALinkTheAddressGoesAndWithOneItIsAskedForAgain()
    {
        var bench = Bound(Hour);
        bench.Stack.SetLink(bench.Card, false, bench.Now);
        Assert.Empty(bench.Card.Addresses);
        bench.Pass(Hour * Second);
        Assert.Empty(bench.Sent());
        bench.Stack.SetLink(bench.Card, true, bench.Now);
        Assert.Equal(Discover, Read(Assert.Single(bench.Sent())).Kind);
    }

    [Fact]
    public void TheAddressIsGivenBackAtTheEnd()
    {
        var bench = Bound(Hour);
        bench.PassUntilSent(Hour * Second);
        bench.Introduce(Server, StackBench.PeerCard);
        Answer(bench, Read(Assert.Single(bench.Sent())), Ack, lease: Hour);
        bench.Stack.ReleaseAddresses(bench.Now);
        var release = Read(Assert.Single(bench.Sent()));
        Assert.Equal((Release, Given, Server, Given, Server), (release.Kind, release.From, release.To, release.Client, release.ServerId));
        Assert.Empty(bench.Card.Addresses);
    }

    [Fact]
    public void DamagedAnswersDoNoHarm()
    {
        var random = new Random(88);
        for (var i = 0; i < 20_000; i++)
        {
            var bench = Begin(i);
            var asked = Read(Assert.Single(bench.Sent()));
            var kind = Offer;
            for (var n = 0; n < 3; n++)
            {
                var message = Message(asked, kind, Server, Hour, "255.255.255.0", Given, Server);
                for (var damage = random.Next(3); damage > 0; damage--)
                    message[random.Next(8) == 0 ? random.Next(message.Length) : random.Next(240, message.Length)] = (byte)random.Next(256);
                Deliver(bench, random.Next(4) == 0 ? message[..random.Next(message.Length)] : message, Server);
                var sent = bench.Sent();
                if (sent.Length != 0 && Frames.TypeOf(sent[^1]) == 0x0800)
                    (asked, kind) = (Read(sent[^1]), Ack);
            }

            bench.Pass(2 * Second);
            Assert.All(bench.Card.Addresses, own => Assert.False(own.Address.IsLoopback || own.Address.IsMulticast || own.Address.IsUnspecified));
            Assert.Equal(0, bench.Lost);
        }
    }

    [Fact]
    public void OptionsCanGoOnWhereTheNamesWouldBe()
    {
        var bench = Begin();
        var asked = Read(Assert.Single(bench.Sent()));
        var message = Message(asked, Offer, Server, Hour, "", Given, Server);
        byte[] overload = [52, 1, 1];
        var end = Array.LastIndexOf(message, (byte)255);
        overload.CopyTo(message, end);
        message[end + 3] = 255;
        byte[] mask = [1, 4, 255, 255, 255, 0, 255];
        mask.CopyTo(message, 108);
        Deliver(bench, message, Server);
        Assert.Equal(Request, Read(Assert.Single(bench.Sent())).Kind);
    }

    private static StackBench Begin(int seed = 1)
    {
        var bench = new StackBench(hasAddress: false, seed);
        bench.Stack.ConfigureIpv4(bench.Card, bench.Now);
        return bench;
    }

    [Fact]
    public void ServersComeWithTheLeaseAndGoWithIt()
    {
        var bench = Begin();
        bench.Stack.SetTime(bench.Now);
        var asked = Assert.Single(bench.Sent());
        Assert.Equal(new byte[] { 1, 3, 6, 42, 58, 59 }, OptionOf(asked, 55));
        Answer(bench, Read(asked), Offer, more: Servers(["192.0.2.9"], []));
        // The offer is not used yet, and three of each are enough; an address that is no other machine's is not taken.
        Assert.Empty(bench.Stack.Servers.All);
        Answer(bench, Read(Assert.Single(bench.Sent())), Ack, more: Servers(["127.0.0.1", "192.0.2.53", "0.0.0.0", "192.0.2.53", "198.51.100.1", "224.0.0.1", "192.0.2.54", "192.0.2.55"], ["192.0.2.123"]));
        Assert.Empty(bench.Stack.Servers.All);
        bench.Pass(Second);
        Assert.Equal(["Names 192.0.2.53", "Names 198.51.100.1", "Names 192.0.2.54", "Time 192.0.2.123"], ServersOf(bench));

        // The same again is no change; others are.
        bench.Sent();
        var changes = bench.Stack.Changes;
        Assert.True(Renewed(bench, Servers(["192.0.2.53", "198.51.100.1", "192.0.2.54"], ["192.0.2.123"])));
        Assert.Equal(changes, bench.Stack.Changes);
        Assert.True(Renewed(bench, Servers(["198.51.100.1", "192.0.2.53"], [])));
        Assert.Equal(["Names 198.51.100.1", "Names 192.0.2.53"], ServersOf(bench));
        Assert.NotEqual(changes, bench.Stack.Changes);
        bench.Stack.SetLink(bench.Card, false, bench.Now);
        Assert.Empty(bench.Stack.Servers.All);
    }

    /// <summary>A machine that got its address and these servers.</summary>
    internal static StackBench BoundWith(string[] names, string[] times)
    {
        var bench = Begin();
        Answer(bench, Read(Assert.Single(bench.Sent())), Offer, lease: uint.MaxValue);
        Answer(bench, Read(Assert.Single(bench.Sent())), Ack, lease: uint.MaxValue, more: Servers(names, times));
        bench.Pass(Second);
        bench.Sent();
        return bench;
    }

    private static bool Renewed(StackBench bench, byte[] more)
    {
        var sent = bench.PassUntilSent(Hour * Second);
        if (Frames.TypeOf(sent[^1]) == 0x0806)
        {
            bench.Introduce(Server, StackBench.PeerCard);
            sent = bench.Sent();
        }

        var request = Read(sent[^1]);
        Answer(bench, request, Ack, more: more);
        return request.Kind == Request;
    }

    private static string[] ServersOf(StackBench bench) => [.. bench.Stack.Servers.All.Select(server => $"{server.Kind} {new IPAddress(Frames.Be32(server.Address.V4))}")];

    private static byte[] Servers(string[] names, string[] times) => [.. List(6, names), .. List(42, times)];

    private static byte[] List(byte option, string[] addresses) => addresses.Length == 0 ? [] : [option, (byte)(4 * addresses.Length), .. addresses.SelectMany(Frames.Ip)];

    private static StackBench Bound(uint lease)
    {
        var bench = Begin();
        Answer(bench, Read(Assert.Single(bench.Sent())), Offer, lease: lease);
        Answer(bench, Read(Assert.Single(bench.Sent())), Ack, lease: lease);
        bench.Pass(Second);
        Assert.Single(bench.Card.Addresses);
        bench.Sent();
        return bench;
    }

    private static void Answer(StackBench bench, Asked asked, byte kind, string server = Server, uint lease = Hour, string mask = "255.255.255.0", string address = Given,
        string gateway = Server, bool isForAnother = false, byte[]? more = null)
    {
        var message = Message(asked, kind, server, lease, mask, address, gateway, more);
        if (isForAnother)
            message[33] ^= 1;
        Deliver(bench, message, server is "" or "255.255.255.255" ? Server : server);
    }

    private static void Deliver(StackBench bench, byte[] message, string server) =>
        bench.Receive(Frames.FromPeer(Frames.Ipv4(server, "255.255.255.255", 17, Frames.Udp(server, "255.255.255.255", 67, 68, message)), Frames.Everybody));

    private static byte[] Message(Asked asked, byte kind, string server, uint lease, string mask, string address, string gateway, byte[]? more = null)
    {
        var message = new byte[400];
        (message[0], message[1], message[2]) = (2, 1, 6);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), asked.Transaction);
        IPAddress.Parse(address).GetAddressBytes().CopyTo(message, 16);
        asked.Card.CopyTo(message, 28);
        byte[] options = [99, 130, 83, 99, 53, 1, kind, .. Address(54, server), .. Address(1, mask), .. Address(3, gateway), 51, 4, (byte)(lease >> 24), (byte)(lease >> 16), (byte)(lease >> 8), (byte)lease, 0, .. more ?? [], 255];
        options.CopyTo(message, 236);
        return message;
    }

    private static byte[] Address(byte option, string address) => address.Length == 0 ? [] : [option, 4, .. IPAddress.Parse(address).GetAddressBytes()];

    private static Asked Read(byte[] frame)
    {
        var message = Frames.UdpDataOf(frame, out var from, out var to, out var source, out var destination);
        Assert.Equal((68, 67), (source, destination));
        Assert.Equal([1, 1, 6, 0], message[..4]);
        Assert.Equal(new byte[] { 99, 130, 83, 99 }, message[236..240]);
        var options = OptionsOf(message);
        return new Asked(options[53][0], BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(4)), from, to, (message[10] & 0x80) != 0, new IPAddress(message[12..16]).ToString(),
            Text(options, 50), Text(options, 54), message[28..34]);
    }

    private static byte[] OptionOf(byte[] frame, byte option) => OptionsOf(Frames.UdpDataOf(frame, out _, out _, out _, out _))[option];

    private static Dictionary<byte, byte[]> OptionsOf(byte[] message)
    {
        var options = new Dictionary<byte, byte[]>();
        for (var at = 240; message[at] != 255; at += 2 + message[at + 1])
            options.Add(message[at], message[(at + 2)..(at + 2 + message[at + 1])]);
        return options;
    }

    private static string Text(Dictionary<byte, byte[]> options, byte option) => options.TryGetValue(option, out var value) ? new IPAddress(value).ToString() : "0.0.0.0";

    private sealed record Asked(byte Kind, uint Transaction, string From, string To, bool WantsBroadcast, string Client, string Requested, string ServerId, byte[] Card);
}
