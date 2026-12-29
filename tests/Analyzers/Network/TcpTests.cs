using DotKernel.Abi;
using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>TCP (#88) against segments that the test writes from the RFCs.</summary>
public sealed class TcpTests
{
    private const ulong Second = StackBench.Second;
    private const ulong Millisecond = 1_000_000;
    private const int Segment = 1448;                       // 1500 without IPv4, TCP and timestamps
    private const TcpFlags Ack = TcpFlags.Acknowledge;
    private const TcpFlags Syn = TcpFlags.Synchronize;
    private const TcpFlags Fin = TcpFlags.Finish;
    private const TcpFlags Rst = TcpFlags.Reset;

    [Fact]
    public void AConnectionIsOpenedWithWhatThisSideCanDo()
    {
        var peer = new TcpPeer();
        var connection = peer.Tcp.Connect(StackBench.Ip(StackBench.Peer), TcpPeer.Port, out _)!;
        var synchronize = Assert.Single(peer.Take());
        Assert.InRange(synchronize.SourcePort, 49152, 65535);
        Assert.Equal(new byte[] { 5, 180 }, synchronize.Option(2)!);
        Assert.Equal(new byte[] { 3 }, synchronize.Option(3)!);
        Assert.Equal(new byte[] {  }, synchronize.Option(4)!);
        Assert.NotNull(synchronize.Option(8));
        Assert.True(connection.IsOpening);
        Assert.Equal((0, 0), (connection.Available, connection.Read(new byte[10])));             // a program can ask too early
        Assert.False(connection.IsReceivingDone);
        // Again after 1, 2, 4 seconds, and given up after three minutes.
        Assert.Empty(peer.TakeAfter(Second - Millisecond));
        Assert.Equal(synchronize.Sequence, Assert.Single(peer.TakeAfter(Millisecond)).Sequence);
        Assert.Single(peer.TakeAfter(2 * Second));
        Assert.Single(peer.TakeAfter(4 * Second));
        peer.TakeAfter(180 * Second);
        Assert.Equal((true, Status.TimedOut), (connection.IsEnded, connection.Failure));
        Assert.Equal((0, 0), (peer.Tcp.Count, peer.Bench.Lost));
    }

    [Fact]
    public void AnIdleConnectionIsAskedOnlyWhenThatIsWanted()
    {
        var peer = TcpPeer.Connected();
        Assert.Empty(peer.TakeAfter(24 * 3600 * Second));   // not unless somebody wants it
        var start = peer.Bench.Now;
        peer.Connection.KeepAlive = 100 * Second;
        var question = Assert.Single(peer.Take());          // it has been silent for longer already
        Assert.Equal((TcpFlags.Acknowledge, 0), (question.Flags, question.Data.Length));
        Assert.Equal(peer.Received - 1, question.Sequence);
        peer.Acknowledge(peer.Received);

        // Data counts as a word too, and each word begins the time again.
        Assert.Empty(peer.TakeAfter(99 * Second));
        peer.Send([1]);
        peer.TakeAfter(Second);
        Assert.Empty(peer.TakeAfter(98 * Second));
        Assert.Equal(peer.Received - 1, Assert.Single(peer.TakeAfter(Second)).Sequence);
        peer.Acknowledge(peer.Received);
        peer.Connection.KeepAlive = 0;
        Assert.Empty(peer.TakeAfter(3600 * Second));
        Assert.Equal((false, Status.Ok), (peer.Connection.IsEnded, peer.Connection.Failure));
        Assert.True(peer.Bench.Now > start);
    }

    [Fact]
    public void AnIdleConnectionEndsAfterSeveralQuestions()
    {
        var peer = TcpPeer.Connected();
        peer.Connection.KeepAlive = 7200 * Second;
        Assert.Empty(peer.TakeAfter(7199 * Second));
        Assert.Single(peer.TakeAfter(2 * Second));
        for (var i = 0; i < 7; i++)
            Assert.Equal(peer.Received - 1, Assert.Single(peer.TakeAfter(75 * Second)).Sequence);
        Assert.False(peer.Connection.IsEnded);
        var last = Assert.Single(peer.TakeAfter(75 * Second));
        Assert.True((last.Flags & Rst) != 0);
        Assert.Equal((true, Status.TimedOut), (peer.Connection.IsEnded, peer.Connection.Failure));
        Assert.Equal((0, 0), (peer.Tcp.Count, peer.Bench.Lost));
    }

    [Fact]
    public void WhileSomethingIsOnItsWayNobodyIsAsked()
    {
        var peer = TcpPeer.Connected();
        peer.Connection.KeepAlive = 10 * Second;
        peer.Connection.Write(Frames.Bytes(5));
        peer.Take();
        // It is sent again, but no question in between.
        Assert.All(peer.TakeAfter(60 * Second), segment => Assert.Equal(5, segment.Data.Length));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]                                     // it knows no options but its segment
    public void DataGoesBothWays(bool hasOptions)
    {
        var peer = TcpPeer.Connected(hasOptions);
        Assert.Equal(TcpEvents.Writable, peer.Events);
        Assert.Equal(5, peer.Connection.Write(Frames.Bytes(5)));
        var sent = Assert.Single(peer.Take());
        Assert.Equal((peer.Received, TcpPeer.First + 1, Ack | TcpFlags.Push), (sent.Sequence, sent.Acknowledgment, sent.Flags));
        Assert.Equal(Frames.Bytes(5), sent.Data);
        peer.Received = sent.End;
        peer.Send(Frames.Bytes(300));                       // past where the numbers wrap around
        Assert.Empty(peer.Take());
        Assert.Equal(peer.Sequence, Assert.Single(peer.TakeAfter(40 * Millisecond)).Acknowledgment);
        Assert.True(peer.Events.HasFlag(TcpEvents.Readable));
        var read = new byte[1000];
        Assert.Equal(300, peer.Connection.Read(read));
        Assert.Equal(Frames.Bytes(300), read[..300]);
        Assert.Equal(0, peer.Connection.Read(read));
        Assert.Equal(0, peer.Tcp.ChunksInUse);
        // Every second one is acknowledged at once.
        peer.Send([1]);
        peer.Send([2]);
        Assert.Equal(peer.Sequence, Assert.Single(peer.Take()).Acknowledgment);
    }

    [Fact]
    public void AConnectionThatComesInIsAnswered()
    {
        var peer = new TcpPeer();
        var arrived = 0;
        var listener = peer.Tcp.Listen(IpAddress.Any4, 8080, () => arrived++, out _)!;
        Begin(peer, 8080);
        var answer = Assert.Single(peer.Take());
        Assert.Equal((Syn | Ack, TcpPeer.First + 1), (answer.Flags, answer.Acknowledgment));
        Assert.Equal((0, null), (arrived, listener.Take()));
        Assert.Equal(answer.Sequence, Assert.Single(peer.TakeAfter(Second)).Sequence);
        peer.Give(TcpPeer.First + 1, answer.Sequence + 1, Ack, [7], to: 8080, options: peer.Timestamps());
        Assert.Equal(1, arrived);
        peer.Accepted(listener);
        Assert.Equal(1, peer.Connection.Available);
        peer.Tcp.Close(listener);
        Assert.False(peer.Connection.IsEnded);              // it has nothing to do with the port any more
        Begin(peer, 8080, from: 81);
        Assert.Equal(Rst | Ack, peer.Take()[^1].Flags);
    }

    [Theory]
    [InlineData((byte)Syn, 0u, TcpPeer.First + 4, (byte)(Rst | Ack))]
    [InlineData((byte)Ack, 1234u, 0u, (byte)Rst)]
    [InlineData((byte)Rst, 0u, 0u, (byte)0)]
    public void WhatBelongsToNothingIsRefused(byte given, uint sequence, uint acknowledgment, byte answered)
    {
        var (flags, expected) = ((TcpFlags)given, (TcpFlags)answered);
        var peer = new TcpPeer();
        peer.Give(TcpPeer.First, 1234, flags, [1, 2, 3], to: 9);
        var sent = peer.Take();
        if (expected == TcpFlags.None)
            Assert.Empty(sent);
        else
            Assert.Equal((sequence, acknowledgment, expected), (Assert.Single(sent).Sequence, sent[0].Acknowledgment, sent[0].Flags));
    }

    [Theory]
    [InlineData(false, 0u, true)]                           // for what it was sent
    [InlineData(false, 1u, false)]
    [InlineData(true, 0u, true)]                            // a router that says so
    [InlineData(true, 9u, false)]
    public void ARefusalEndsTheOpeningOnlyIfItFits(bool isError, uint off, bool ends)
    {
        var peer = new TcpPeer();
        var connection = peer.Tcp.Connect(StackBench.Ip(StackBench.Peer), TcpPeer.Port, out _)!;
        var synchronize = Assert.Single(peer.Take());
        if (isError)
            Error(peer, 3, 3, synchronize.SourcePort, synchronize.Sequence + off);
        else
            peer.Give(0, synchronize.Sequence + 1 + off, Rst | Ack, [], to: synchronize.SourcePort);
        peer.Take();
        Assert.Equal((ends, ends ? Status.PeerDied : Status.Ok), (connection.IsEnded, connection.Failure));
    }

    [Fact]
    public void AStrangerCannotBreakAConnection()
    {
        var peer = TcpPeer.Connected();
        peer.Connection.Write([1]);
        peer.Received = peer.Take()[0].End;
        peer.Send([]);
        // Each of these is only asked about: a real one is then said again, and fits (RFC 5961).
        foreach (var give in new Action[]
        {
            () => peer.Give(peer.Sequence + 100, 0, Rst, []),
            () => peer.Give(peer.Sequence, peer.Received, Syn, [], options: peer.SynOptions()),
            () => peer.Give(peer.Sequence, peer.Received + 5, Ack, [9]),
            () => peer.Give(peer.Sequence, peer.Received - 200_000, Ack, [9]),
        })
        {
            give();
            var answer = Assert.Single(peer.Take());
            Assert.Equal((Ack, peer.Sequence, peer.Received, 0), (answer.Flags, answer.Acknowledgment, answer.Sequence, answer.Data.Length));
        }

        peer.Give(peer.Sequence - 1, 0, Rst, []);           // outside the window
        Error(peer, 3, 1, peer.Theirs, peer.Received - 1);
        Assert.Empty(peer.Take());
        Assert.Equal((false, 0), (peer.Connection.IsEnded, peer.Connection.Available));
        // Only so many answers in a second.
        for (var i = 0; i < 100; i++)
            peer.Give(peer.Sequence + 100, 0, Rst, []);
        Assert.InRange(peer.Take().Length, 1, 10);
        peer.Give(peer.Sequence, 0, Rst, []);
        peer.Take();
        Assert.Equal((true, Status.PeerDied), (peer.Connection.IsEnded, peer.Connection.Failure));
    }

    [Fact]
    public void AnOldSegmentIsKnownByItsTimestamp()
    {
        var peer = TcpPeer.Connected();
        peer.Timestamp += 100;
        peer.Send([1]);
        peer.Send([2]);
        peer.Take();
        peer.Timestamp -= 50;
        peer.Give(peer.Sequence, peer.Received, Ack, [3]);
        Assert.Single(peer.Take());
        Assert.Equal(2, peer.Connection.Available);
        peer.Give(peer.Sequence, peer.Received, Ack, [3], options: []);
        Assert.Equal(2, peer.Connection.Available);
    }

    [Fact]
    public void WhatComesInAnotherOrderIsPutTogether()
    {
        var peer = TcpPeer.Connected();
        var data = Frames.Bytes(900);
        var start = peer.Sequence;
        void Give(int from, int to) => peer.Give(start + (uint)from, peer.Received, Ack, data[from..to]);
        Give(200, 300);
        Assert.Equal([start + 200, start + 300], Assert.Single(peer.Take()).Selective);
        Give(400, 500);
        Assert.Equal([start + 400, start + 500, start + 200, start + 300], Assert.Single(peer.Take()).Selective);
        Give(250, 450);                                     // joins them
        Assert.Equal([start + 200, start + 500], Assert.Single(peer.Take()).Selective);
        Assert.Equal(0, peer.Connection.Available);
        Give(0, 220);
        var answer = Assert.Single(peer.Take());
        Assert.Equal((start + 500, 0), (answer.Acknowledgment, answer.Selective.Length));
        Give(100, 900);                                     // most of it again
        Assert.Equal(start + 900, Assert.Single(peer.Take()).Acknowledgment);
        var read = new byte[900];
        Assert.Equal(900, peer.Connection.Read(read));
        Assert.Equal(data, read);
    }

    [Fact]
    public void TheWindowClosesAndOpensAgain()
    {
        var peer = TcpPeer.Connected(scale: 3);
        var all = 0;
        TcpPeer.Segment last = null!;
        for (; all < TcpReceiver.Capacity; all += 1024)
        {
            peer.Send(new byte[1024]);
            last = peer.TakeAfter(40 * Millisecond)[^1];
            Assert.Equal((TcpReceiver.Capacity - all - 1024) / 8, last.Window);
        }

        peer.Give(peer.Sequence, peer.Received, Ack, [1]);
        Assert.Equal((peer.Sequence, 0), (Assert.Single(peer.Take()).Acknowledgment, last.Window));
        var read = new byte[Segment];
        peer.Connection.Read(read);                         // not for so little
        Assert.Empty(peer.Take());
        peer.Connection.Read(read);
        Assert.Equal(2 * Segment / 8, Assert.Single(peer.Take()).Window);
    }

    [Fact]
    public void AClosedWindowIsAskedAbout()
    {
        var peer = TcpPeer.Connected(window: 1000);
        peer.Connection.IsPrompt = true;
        peer.Connection.Write(Frames.Bytes(3000));
        var sent = Assert.Single(peer.Take());
        Assert.Equal(1000, sent.Data.Length);
        peer.Acknowledge(sent.End, window: 0);
        Assert.Empty(peer.Take());
        ulong wait = 1;
        for (var i = 0; i < 10; i++)
        {
            Assert.Empty(peer.TakeAfter((wait * Second) - Millisecond));
            var probe = Assert.Single(peer.TakeAfter(Millisecond));
            Assert.Equal((sent.End - 1, 0), (probe.Sequence, probe.Data.Length));
            peer.Acknowledge(sent.End, window: 0);
            wait = Math.Min(wait * 2, 60);
        }

        peer.Acknowledge(sent.End, window: 2000);
        Assert.Equal(Frames.Bytes(3000)[1000..], peer.Take().SelectMany(each => each.Data));
        // And when nobody answers any more it ends.
        peer.Acknowledge(peer.Received + 2000, window: 0);
        peer.Connection.Write([1]);
        peer.TakeAfter(170 * Second);
        Assert.Equal((true, Status.TimedOut), (peer.Connection.IsEnded, peer.Connection.Failure));
    }

    [Fact]
    public void SmallPiecesWaitForTheAnswerUnlessTold()
    {
        var peer = TcpPeer.Connected();
        peer.Connection.Write([1]);
        peer.Connection.Write([2]);
        peer.Connection.Write([3]);
        var first = Assert.Single(peer.Take());
        peer.Acknowledge(first.End);
        Assert.Equal([2, 3], Assert.Single(peer.Take()).Data);
        peer.Connection.IsPrompt = true;
        peer.Connection.Write([4]);
        Assert.Equal([4], Assert.Single(peer.Take()).Data);
    }

    [Fact]
    public void ALostSegmentIsSentAgainAloneWhenLaterOnesArrived()
    {
        var peer = TcpPeer.Connected();
        var sent = SendTen(peer);
        peer.Bench.Pass(40 * Millisecond);
        peer.Acknowledge(sent[1].End, selective: [sent[3].Sequence, sent[4].End]);
        Assert.Empty(peer.Take());                          // it may only be late
        peer.Acknowledge(sent[1].End, selective: [sent[3].Sequence, sent[5].End]);
        Assert.Equal(sent[2].Sequence, Assert.Single(peer.Take()).Sequence);
        peer.Acknowledge(sent[1].End, selective: [sent[3].Sequence, sent[9].End]);
        Assert.Empty(peer.Take());
        peer.Acknowledge(sent[9].End);
        peer.Take();
        Assert.True(peer.Connection.IsAllSent);
    }

    [Fact]
    public void AfterALittleTimeOneLaterSegmentIsEnough()
    {
        var peer = TcpPeer.Connected();
        var sent = SendTen(peer);
        peer.Bench.Pass(40 * Millisecond);
        peer.Acknowledge(sent[1].End, selective: [sent[3].Sequence, sent[3].End]);
        Assert.Empty(peer.Take());
        Assert.Equal(sent[2].Sequence, Assert.Single(peer.TakeAfter(10 * Millisecond)).Sequence);
    }

    [Fact]
    public void ASegmentThatIsLostTwiceIsSentAThirdTime()
    {
        var peer = TcpPeer.Connected();
        var sent = SendTen(peer);
        peer.Connection.Write(new byte[10 * Segment]);
        peer.Bench.Pass(40 * Millisecond);
        peer.Acknowledge(sent[0].Sequence, selective: [sent[1].Sequence, sent[4].End]);
        var again = peer.Take();
        Assert.Equal(sent[0].Sequence, again[0].Sequence);
        peer.Bench.Pass(40 * Millisecond);
        peer.Acknowledge(sent[0].Sequence, selective: [sent[1].Sequence, sent[9].End]);
        var more = peer.Take();                             // new ones, after it
        Assert.NotEmpty(more);
        peer.Bench.Pass(40 * Millisecond);
        peer.Acknowledge(sent[0].Sequence, selective: [sent[1].Sequence, more[^1].End]);
        Assert.Equal(sent[0].Sequence, peer.Take()[0].Sequence);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheLastSegmentIsSentAgainSoon(bool wasOnlyLate)
    {
        var peer = TcpPeer.Connected();
        var sent = SendTen(peer);
        peer.Bench.Pass(40 * Millisecond);
        peer.Acknowledge(sent[7].End);
        Assert.Empty(peer.Take());
        var again = Assert.Single(peer.TakeAfter(200 * Millisecond));
        Assert.Equal(sent[9].Sequence, again.Sequence);
        if (wasOnlyLate)
        {
            peer.Acknowledge(sent[9].End);
            Assert.Empty(peer.Take());
        }
        else
        {
            // Its answer shows that the one before it is missing.
            peer.Acknowledge(sent[7].End, selective: [sent[9].Sequence, sent[9].End]);
            Assert.Equal(sent[8].Sequence, Assert.Single(peer.TakeAfter(20 * Millisecond)).Sequence);
            peer.Acknowledge(sent[9].End);
        }

        Assert.Empty(peer.TakeAfter(5 * Second));
        Assert.True(peer.Connection.IsAllSent);
    }

    [Fact]
    public void WithoutSelectiveAcknowledgmentsRepeatedOnesTellOfALoss()
    {
        var peer = TcpPeer.Connected(hasOptions: false);
        var sent = SendTen(peer);
        peer.Acknowledge(sent[1].End);
        for (var i = 0; i < 2; i++)
            peer.Acknowledge(sent[1].End);
        Assert.Empty(peer.Take());
        peer.Acknowledge(sent[1].End);
        Assert.Equal(sent[2].Sequence, Assert.Single(peer.Take()).Sequence);
        // It arrived, but another is missing too (RFC 6582).
        peer.Acknowledge(sent[4].End);
        Assert.Equal(sent[5].Sequence, Assert.Single(peer.Take()).Sequence);
        peer.Acknowledge(sent[9].End);
        peer.Take();
        Assert.True(peer.Connection.IsAllSent);
    }

    [Fact]
    public void WithoutAnyAnswerItWaitsLongerEachTimeAndGivesUp()
    {
        var peer = TcpPeer.Connected(hasOptions: false);
        var sent = SendTen(peer);
        ulong wait = 1;
        for (var i = 0; i < 6; i++, wait *= 2)
        {
            Assert.Empty(peer.TakeAfter((wait * Second) - Millisecond));
            Assert.Equal(sent[0].Sequence, peer.TakeAfter(Millisecond)[0].Sequence);
        }

        Assert.Equal(Rst | Ack, peer.TakeAfter(60 * Second)[^1].Flags);
        Assert.Equal((true, Status.TimedOut, 0), (peer.Connection.IsEnded, peer.Connection.Failure, peer.Tcp.ChunksInUse));
    }

    [Theory]
    [InlineData((ushort)1000, 948)]
    [InlineData((ushort)100, 524)]                          // nobody has to be believed that much
    public void AShorterWayIsUsedAtOnce(ushort mtu, int expected)
    {
        var peer = TcpPeer.Connected();
        var sent = SendTen(peer);
        Error(peer, 3, 4, peer.Theirs, sent[0].Sequence, mtu);
        Assert.Equal((sent[0].Sequence, expected), (peer.Take()[0].Sequence, peer.Bench.Stack.Tcp.Count == 1 ? expected : 0));
        peer.Acknowledge(sent[9].End);
        peer.Connection.Write(new byte[expected * 2]);
        Assert.All(peer.Take(), each => Assert.Equal(expected, each.Data.Length));
    }

    [Fact]
    public void WhereLongSegmentsVanishShorterOnesAreTried()
    {
        var peer = TcpPeer.Connected(hasOptions: false);
        SendTen(peer);
        Assert.Equal([1460, 1460, 536, 536], new ulong[] { 1, 2, 4, 8 }.Select(wait => peer.TakeAfter(wait * Second)[0].Data.Length));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothSidesFinish(bool isFirst)
    {
        var peer = TcpPeer.Connected();
        if (isFirst)
        {
            peer.Connection.Write([1]);
            peer.Connection.Finish();
            var sent = peer.Take()[^1];
            Assert.True(sent.Flags.HasFlag(Fin));
            peer.Received = sent.End + 1;
            Assert.Equal(0, peer.Connection.Write([2]));
            peer.Send([3]);                                 // the other side can go on
            Assert.Equal(1, peer.Connection.Available);
            peer.Send([4], Fin);
        }
        else
        {
            peer.Send([3, 4], Fin);
        }

        Assert.Equal(peer.Sequence, Assert.Single(peer.Take()).Acknowledgment);
        Assert.True(peer.Connection.IsReceivingDone);
        var read = new byte[10];
        Assert.Equal(2, peer.Connection.Read(read));
        if (isFirst)
        {
            // Its port is kept for a minute, and what comes again is acknowledged again.
            peer.Give(peer.Sequence - 1, peer.Received, Ack | Fin, []);
            Assert.Single(peer.Take());
            Assert.False(peer.Connection.IsEnded);
            peer.TakeAfter(60 * Second);
        }
        else
        {
            peer.Connection.Finish();
            var sent = Assert.Single(peer.Take());
            peer.Acknowledge(sent.End + 1);
            peer.Take();
        }

        Assert.Equal((true, Status.Ok, 0, 0), (peer.Connection.IsEnded, peer.Connection.Failure, peer.Tcp.Count, peer.Tcp.ChunksInUse));
    }

    [Fact]
    public void WhatNobodyWillReadIsRefused()
    {
        var peer = TcpPeer.Connected();
        peer.Connection.Write([1]);
        peer.Connection.Abandon();
        peer.Tcp.Touch(peer.Connection);
        peer.Received = peer.Take()[^1].End + 1;
        peer.Send([]);
        peer.Send([1]);
        Assert.True(peer.Take()[^1].Flags.HasFlag(Rst));
        Assert.Equal((0, 0), (peer.Tcp.Count, peer.Tcp.ChunksInUse));

        peer = TcpPeer.Connected();                         // or what was there already
        peer.Send([1]);
        peer.Connection.Abandon();
        peer.Tcp.Touch(peer.Connection);
        Assert.True(peer.Take()[^1].Flags.HasFlag(Rst));
        Assert.Equal((0, 0), (peer.Tcp.Count, peer.Tcp.ChunksInUse));

        peer = TcpPeer.Connected();                         // and nobody waits for ever for the other side to finish
        peer.Connection.Abandon();
        peer.Tcp.Touch(peer.Connection);
        peer.Acknowledge(Assert.Single(peer.Take()).End + 1);
        peer.TakeAfter(60 * Second);
        Assert.Equal(0, peer.Tcp.Count);
    }

    [Fact]
    public void AFloodOfBeginningsLeavesRoom()
    {
        var peer = new TcpPeer();
        var listener = peer.Tcp.Listen(IpAddress.Any4, 8080, () => { }, out _)!;
        for (var i = 0; i < 1000; i++)
            Begin(peer, 8080, from: (ushort)(1000 + i));
        Assert.Equal(64, peer.Tcp.Count);
        Assert.Equal(1000, peer.Take().Length);
        peer.Sequence = TcpPeer.First;
        Begin(peer, 8080);
        peer.Give(TcpPeer.First + 1, Assert.Single(peer.Take()).Sequence + 1, Ack, [], to: 8080);
        Assert.NotNull(listener.Take());
        peer.TakeAfter(60 * Second);
        Assert.Equal((1, 0), (peer.Tcp.Count, peer.Tcp.ChunksInUse));
    }

    [Fact]
    public void NumbersBeginWhereNobodyCanGuess()
    {
        var firsts = new HashSet<uint>();
        for (var seed = 1; seed <= 50; seed++)
        {
            var peer = new TcpPeer(seed: seed);
            peer.Tcp.Connect(StackBench.Ip(StackBench.Peer), TcpPeer.Port, out _);
            peer.Tcp.Connect(StackBench.Ip(StackBench.Peer), TcpPeer.Port, out _);
            foreach (var each in peer.Take())
                firsts.Add(each.Sequence >> 16);
        }

        Assert.InRange(firsts.Count, 98, 100);
    }

    [Fact]
    public void WithoutAWayThereIsNoConnection()
    {
        var bench = new StackBench(hasAddress: false);
        Assert.Null(bench.Stack.Tcp.Connect(StackBench.Ip(StackBench.Peer), 80, out var status));
        Assert.Equal(Status.NotFound, status);
        Assert.Null(bench.Stack.Tcp.Connect(IpAddress.Any4, 80, out status));
        Assert.Equal(Status.InvalidArgument, status);
        Assert.NotNull(bench.Stack.Tcp.Listen(IpAddress.Any4, 80, () => { }, out _));
        Assert.Null(bench.Stack.Tcp.Listen(IpAddress.Loopback4, 80, () => { }, out status));
        Assert.Equal(Status.AlreadyExists, status);
    }

    private static TcpPeer.Segment[] SendTen(TcpPeer peer)
    {
        var length = peer.SynOptions().Length > 4 ? Segment : Segment + 12;
        Assert.Equal(length * 10, peer.Connection.Write(new byte[length * 10]));
        var sent = peer.Take();
        Assert.Equal(10, sent.Length);                      // as much as is allowed at the start (RFC 6928)
        return sent;
    }

    private static void Begin(TcpPeer peer, ushort to, ushort from = TcpPeer.Port) =>
        peer.Give(TcpPeer.First, 0, Syn, [], options: peer.SynOptions(), from: from, to: to);

    // What a router quotes: the packet's header, the ports and the sequence number.
    private static void Error(TcpPeer peer, byte type, byte code, ushort from, uint sequence, ushort mtu = 0) =>
        peer.Bench.Receive(Frames.FromPeer(Frames.Ipv4(StackBench.Gateway, StackBench.Own, 1, Frames.Icmp(type, code,
            [0, 0, (byte)(mtu >> 8), (byte)mtu, .. Frames.Ipv4(StackBench.Own, StackBench.Peer, 6, [(byte)(from >> 8), (byte)from, 0, (byte)TcpPeer.Port, .. Frames.Be32(sequence)])]))));
}
