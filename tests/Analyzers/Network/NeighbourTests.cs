using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>ARP and what the stack believes of its neighbours (#88).</summary>
public sealed class NeighbourTests
{
    private const string Own = StackBench.Own;
    private const string Peer = StackBench.Peer;
    private const ulong OwnCard = StackBench.OwnCard;
    private const ulong PeerCard = StackBench.PeerCard;
    private const ulong OtherCard = 0x0A0B0C005452;
    private const ulong Second = StackBench.Second;

    [Fact]
    public void AQuestionForItsAddressIsAnswered()
    {
        var bench = new StackBench();
        bench.Receive(Frames.Arp(1, PeerCard, Peer, 0, Own));
        Assert.Equal(Frames.Arp(2, OwnCard, Own, PeerCard, Peer), Assert.Single(bench.Sent()));
    }

    [Theory]
    [InlineData("192.0.2.11")]                              // another's
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    public void AQuestionForAnotherAddressIsNot(string target)
    {
        var bench = new StackBench();
        bench.Receive(Frames.Arp(1, PeerCard, Peer, 0, target));
        Assert.Empty(bench.Sent());
    }

    [Fact]
    public void AProbeIsAnsweredAndNotRemembered()
    {
        var bench = new StackBench();
        bench.Receive(Frames.Arp(1, PeerCard, "0.0.0.0", 0, Own));
        Assert.Single(bench.Sent());
        Assert.Equal(0, bench.Card.Neighbours4.Count);
    }

    [Fact]
    public void APacketWaitsUntilTheNeighbourIsKnown()
    {
        var bench = new StackBench();
        Assert.NotNull(bench.Stack.BeginPing(StackBench.Ip(Peer), Second, bench.Now, out _));
        Assert.Equal(Frames.Arp(1, OwnCard, Own, 0, Peer), Assert.Single(bench.Sent()));
        bench.Introduce(Peer, PeerCard);
        var frame = Assert.Single(bench.Sent());
        Assert.Equal(PeerCard, Frames.To(frame));
        Assert.Equal(0x0800, Frames.TypeOf(frame));
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void WhatIsBeyondTheCableGoesToTheGateway()
    {
        var bench = new StackBench();
        bench.Stack.BeginPing(StackBench.Ip("198.51.100.7"), Second, bench.Now, out _);
        Assert.Equal(Frames.Arp(1, OwnCard, Own, 0, StackBench.Gateway), Assert.Single(bench.Sent()));
        bench.Introduce(StackBench.Gateway, OtherCard);
        var frame = Assert.Single(bench.Sent());
        Frames.DataOf(frame, out _, out var destination, out _);
        Assert.Equal(OtherCard, Frames.To(frame));
        Assert.Equal("198.51.100.7", destination);
    }

    [Fact]
    public void ASilentNeighbourIsAskedThreeTimes()
    {
        var bench = new StackBench();
        for (var i = 0; i < 10; i++)
            bench.Stack.BeginPing(StackBench.Ip(Peer), 60 * Second, bench.Now, out _);
        bench.Pass(20 * Second);
        Assert.Equal(3, bench.Sent().Length);
        Assert.Equal(0, bench.Card.Neighbours4.Count);
        Assert.Equal(0, bench.Lost);
    }

    [Fact]
    public void AnAnswerThatNobodyAskedForIsIgnored()
    {
        var bench = new StackBench();
        bench.Introduce(Peer, PeerCard);
        Assert.Equal(0, bench.Card.Neighbours4.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NobodyTakesTheAddressOfANeighbourThatIsStillThere(bool isAnswer)
    {
        var bench = Acquainted();
        bench.Receive(isAnswer ? Frames.Arp(2, OtherCard, Peer, OwnCard, Own) : Frames.Arp(1, OtherCard, Peer, 0, Own));
        // The one that is known is asked, and answers.
        Assert.Contains(bench.Sent(), frame => Frames.To(frame) == PeerCard && Frames.TypeOf(frame) == 0x0806);
        bench.Introduce(Peer, PeerCard);
        Assert.Equal(PeerCard, WhereAPingGoes(bench));
    }

    [Fact]
    public void ANeighbourWithANewCardIsFoundAgain()
    {
        var bench = Acquainted();
        bench.Receive(Frames.Arp(1, OtherCard, Peer, 0, Own));
        bench.Pass((3 * Second) + 1);                       // the old one is silent, and everybody is asked
        Assert.Contains(bench.Sent(), frame => Frames.To(frame) == Frames.Everybody);
        bench.Introduce(Peer, OtherCard);
        Assert.Equal(OtherCard, WhereAPingGoes(bench));
    }

    [Fact]
    public void AnOldEntryIsUsedAndThenChecked()
    {
        var bench = Acquainted();
        bench.Pass(40 * Second);
        Assert.Empty(bench.Sent());                         // nobody is asked about one that is not used
        Assert.Equal(PeerCard, WhereAPingGoes(bench));
        bench.Pass(6 * Second);
        Assert.Equal(Frames.Arp(1, OwnCard, Own, 0, Peer, to: PeerCard), bench.Sent()[0]);
    }

    [Fact]
    public void ManyNeighboursDoNotPushOutOneThatIsUsed()
    {
        var bench = Acquainted();
        for (var i = 0; i < 2000; i++)
        {
            // From the whole of a larger network, so that there are enough of them.
            if (i == 0)
                bench.Stack.SetAddress4(bench.Card, StackBench.Ip("10.0.0.1"), 8, IpAddress.Any4);
            bench.Receive(Frames.Arp(1, OtherCard, $"10.1.{i / 250}.{(i % 250) + 1}", 0, "10.0.0.1"));
            if (i == 100)
            {
                bench.Stack.BeginPing(StackBench.Ip("10.9.9.9"), Second, bench.Now, out _);
                bench.Receive(Frames.Arp(2, PeerCard, "10.9.9.9", OwnCard, "10.0.0.1"));
            }
        }

        bench.Sent();
        Assert.Equal(256, bench.Card.Neighbours4.Count);
        bench.Stack.BeginPing(StackBench.Ip("10.9.9.9"), Second, bench.Now, out _);
        Assert.Equal(PeerCard, Frames.To(Assert.Single(bench.Sent())));
    }

    [Fact]
    public void ALinkThatWentTakesItsNeighboursAlong()
    {
        var bench = Acquainted();
        bench.Stack.BeginPing(StackBench.Ip("192.0.2.30"), Second, bench.Now, out _);
        bench.Stack.SetLink(bench.Card, false, bench.Now);
        Assert.Equal(0, bench.Card.Neighbours4.Count);
        Assert.Equal(0, bench.Lost);
        Assert.Null(bench.Stack.BeginPing(StackBench.Ip(Peer), Second, bench.Now, out _));
    }

    [Fact]
    public void ANonsensicalSenderIsNotBelieved()
    {
        var bench = new StackBench();
        bench.Receive(Frames.Arp(1, PeerCard, Own, 0, Own));                                     // this machine's own address
        bench.Receive(Frames.Arp(1, PeerCard, "192.0.2.255", 0, Own));                           // everybody
        bench.Receive(Frames.Arp(1, PeerCard, "198.51.100.1", 0, Own));                          // from beyond the cable
        bench.Receive(Frames.Arp(1, PeerCard | 1, Peer, 0, Own));                                // a group's hardware address
        var lying = Frames.Arp(1, PeerCard, Peer, 0, Own);
        lying[6] ^= 4;                                                                          // the frame came from another
        bench.Receive(lying);
        Assert.Equal(0, bench.Card.Neighbours4.Count);
    }

    [Fact]
    public void ANeighbourWhoseAnswersAreLostStaysWhileDataArrives()
    {
        var peer = TcpPeer.Connected();
        for (var i = 0; i < 100; i++)
        {
            peer.Connection.Write([1]);
            peer.Bench.Pass(Second);
            var sent = peer.Bench.Sent();
            Assert.DoesNotContain(sent, frame => Frames.TypeOf(frame) == 0x0806);
            peer.Acknowledge(peer.Received + 1);
        }
    }

    private static StackBench Acquainted()
    {
        var bench = new StackBench();
        bench.Stack.BeginPing(StackBench.Ip(Peer), Second, bench.Now, out _);
        bench.Introduce(Peer, PeerCard);
        bench.Sent();
        return bench;
    }

    private static ulong WhereAPingGoes(StackBench bench)
    {
        bench.Sent();
        bench.Stack.BeginPing(StackBench.Ip(Peer), Second, bench.Now, out _);
        return Frames.To(Assert.Single(bench.Sent()));
    }
}
