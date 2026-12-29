using DotKernel.Abi;
using DotKernel.Drivers.Net;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Sdk.Testing;
using DotKernel.Tests.Analyzers.Block;
using Xunit;

namespace DotKernel.Tests.Analyzers.Net;

/// <summary>The driver's side of a network card (#86), with a client that reaches it as another process does.</summary>
[Collection(BlockCollection.Name)]
public sealed class NetSessionTests
{
    private const ulong Address = 0x5634_1200_5452;
    private const int Mtu = 1500;
    private const int BatchPages = INetDevice.MaxBatchBytes / PageBuffer.PageBytes;
    private const NetOffloads All = NetOffloads.SendChecksum | NetOffloads.ReceiveChecksum | NetOffloads.Segment4 | NetOffloads.Segment6;

    private static byte[] Frame(int length, int seed) => [.. Enumerable.Range(0, length).Select(i => (byte)((i * 7) + seed))];

    [Fact]
    public void FramesGoBothWaysInOrder()
    {
        using var card = new Card();
        Assert.Equal((Address, (uint)Mtu, NetOffloads.None), (card.Address, card.Mtu, card.Offloads));
        card.Send(Frame(60, 1), Frame(1514, 2));
        card.Send(Frame(14, 3));
        Assert.Equal(2, card.Wakes);
        Assert.Equal([Frame(60, 1), Frame(1514, 2), Frame(14, 3)], card.TakeAll());
        Assert.Equal((NetBatchKind.Sent, 2), card.Next().Head);
        Assert.Equal((NetBatchKind.Sent, 1), card.Next().Head);
        Assert.Equal(Status.WouldBlock, card.Device.NextEnded(out _, out _, out _));

        card.GiveMemory();
        card.Session.Received(Frame(60, 4), NetFrameFlags.ChecksumIsGood);
        card.Session.Received(Frame(1514, 5));
        Assert.Equal(Status.WouldBlock, card.Device.NextEnded(out _, out _, out _));
        card.Session.EndReceiving();
        var (head, frames) = card.Next();
        Assert.Equal((NetBatchKind.Received, 2), head);
        Assert.Equal([Frame(60, 4), Frame(1514, 5)], frames);
    }

    [Fact]
    public void TheClientIsToldOfWhatChanges()
    {
        using var card = new Card();
        Assert.False(card.WasSignalled());
        card.Session.SetLink(true, 1_000_000_000);
        Assert.True(card.WasSignalled());
        card.Session.SetLink(true, 1_000_000_000);
        Assert.False(card.WasSignalled());
        Assert.Equal(Status.Ok, card.Device.GetLink(out var isUp, out var speed));
        Assert.Equal((true, 1_000_000_000UL), (isUp, speed));
        card.Session.SetLink(false, 1_000_000_000);
        Assert.True(card.WasSignalled());
        card.Device.GetLink(out isUp, out speed);
        Assert.Equal((false, 0UL), (isUp, speed));
        card.Session.Stop();
        Assert.Equal(Status.DeviceRemoved, card.Device.GetLink(out _, out _));
        Assert.Equal(Status.DeviceRemoved, card.Device.Receive(NetBatch.Allocate(1, out _)!.Detach()));
        Assert.Equal(Status.DeviceRemoved, card.Device.NextEnded(out _, out _, out _));
    }

    // What a call looks like whose memory this process could not pay for (#181).
    [Fact]
    public void ABatchThatDidNotComeIsNoSignThatTheCardIsGone()
    {
        using var card = new Card();
        Assert.Equal(Status.QuotaExceeded, card.Device.Receive(default));
        Assert.Equal(Status.QuotaExceeded, card.Device.Send(default, 1));
        Assert.Equal(Status.Ok, card.Device.GetLink(out _, out _));
    }

    [Fact]
    public void WithoutMemoryFramesAreDroppedAndCounted()
    {
        using var card = new Card();
        card.Session.Received(Frame(60, 1));
        Assert.Equal(1UL, card.Session.Dropped);
        // One page has room for one large frame; the next goes into the next batch, and one that fits none is dropped.
        card.GiveMemory(pages: 1);
        card.GiveMemory(pages: 1);
        card.Session.Received(Frame(1514, 2));
        card.Session.Received(Frame(1514, 3));
        card.Session.Received(Frame(3000, 4));
        Assert.Equal(2UL, card.Session.Dropped);
        card.Session.EndReceiving();
        Assert.Equal([Frame(1514, 2)], card.Next().Frames);
        Assert.Equal([Frame(1514, 3)], card.Next().Frames);
    }

    /// <summary>A client that does not fetch for a while gets full batches, not many with a frame each.</summary>
    [Fact]
    public void BatchesFillUpWhileTheClientIsBusy()
    {
        using var card = new Card();
        card.GiveMemory();
        card.GiveMemory();
        for (var i = 0; i < 30; i++)
        {
            card.Session.Received(Frame(1000, i));
            card.Session.EndReceiving();
        }

        Assert.Equal(0UL, card.Session.Dropped);
        Assert.Equal([Frame(1000, 0)], card.Next().Frames);
        Assert.Equal(Enumerable.Range(1, 29).Select(i => Frame(1000, i)), card.Next().Frames);
        Assert.Equal(Status.WouldBlock, card.Device.NextEnded(out _, out _, out _));
    }

    [Fact]
    public void NoMoreIsTakenThanWasAgreed()
    {
        using var card = new Card();
        for (var i = 0; i < INetDevice.MaxBatches; i++)
        {
            card.GiveMemory(pages: 1);
            card.Send(Frame(60, i));
        }

        Assert.Equal(Status.WouldBlock, card.Device.Receive(NetBatch.Allocate(1, out _)!.Detach()));
        Assert.Equal(Status.WouldBlock, card.Device.Send(NetBatch.Allocate(1, out _)!.Detach(), 0));
        // Also not while the ends wait to be fetched.
        card.TakeAll();
        Assert.Equal(Status.WouldBlock, card.Device.Send(NetBatch.Allocate(1, out _)!.Detach(), 0));
        card.Next();
        card.Send(Frame(60, 1));
        Assert.Equal(Status.InvalidArgument, card.Device.Send(PageBuffer.Allocate(BatchPages + 1, out _).Detach(), 0));
        Assert.Equal(Status.InvalidArgument, card.Device.Send(PageBuffer.Allocate(1, out _).Detach(), INetDevice.MaxFrames + 1));
        Assert.NotEqual(Status.Ok, card.Device.Send(default, 0));
    }

    [Fact]
    public void ANewSessionEndsTheOneBefore()
    {
        using var card = new Card();
        card.Send(Frame(60, 1), Frame(60, 2));
        card.GiveMemory();
        Assert.True(card.Session.TryTake(new byte[card.Session.MostBytes], out _));
        card.Session.Received(Frame(60, 3));
        card.Open();
        Assert.Empty(card.TakeAll());
        card.Session.Received(Frame(60, 4));
        Assert.Equal(1UL, card.Session.Dropped);
        Assert.Equal(Status.WouldBlock, card.Device.NextEnded(out _, out _, out _));
        card.Send(Frame(60, 5));
        Assert.Equal([Frame(60, 5)], card.TakeAll());
        Assert.Equal((NetBatchKind.Sent, 1), card.Next().Head);
    }

    /// <summary>flags, start, offset, segment, length, what the card offers, whether it is sent.</summary>
    [Theory]
    [InlineData(1, 34, 16, 0, 60, NetOffloads.SendChecksum, true)]
    [InlineData(1, 34, 16, 0, 60, NetOffloads.None, false)]
    [InlineData(1, 34, 24, 0, 60, NetOffloads.SendChecksum, true)]
    [InlineData(1, 34, 25, 0, 60, NetOffloads.SendChecksum, false)]
    [InlineData(1, 65535, 65535, 0, 60, NetOffloads.SendChecksum, false)]
    [InlineData(1, 13, 16, 0, 60, NetOffloads.SendChecksum, false)]
    [InlineData(2, 0, 0, 0, 60, All, false)]
    [InlineData(0x8000, 0, 0, 0, 60, All, false)]
    [InlineData(0, 0, 0, 0, Mtu + 18, NetOffloads.None, true)]
    [InlineData(0, 0, 0, 0, Mtu + 19, NetOffloads.None, false)]
    [InlineData(0, 0, 0, 0, Mtu + 19, All, false)]
    [InlineData(5, 34, 16, 1448, 40_000, All, true)]
    [InlineData(9, 54, 16, 1428, 40_000, All, true)]
    [InlineData(4, 34, 16, 1448, 40_000, All, false)]
    [InlineData(13, 34, 16, 1448, 40_000, All, false)]
    [InlineData(5, 34, 16, 0, 40_000, All, false)]
    [InlineData(5, 34, 16, Mtu + 1, 40_000, All, false)]
    [InlineData(9, 34, 16, 1448, 40_000, NetOffloads.SendChecksum | NetOffloads.Segment4, false)]
    [InlineData(0, 0, 0, 0, 13, All, false)]
    public void OnlyWhatWasOfferedIsSent(int flags, int start, int offset, int segment, int length, NetOffloads offloads, bool isSent)
    {
        using var card = new Card(offloads);
        var batch = NetBatch.Allocate(BatchPages, out _)!;
        Assert.True(batch.TryAdd(Frame(length, 1), new NetFrame(length, (NetFrameFlags)flags, start, offset, segment)));
        Assert.True(batch.TryAdd(Frame(60, 2), new NetFrame(60)));
        Assert.Equal(Status.Ok, card.Device.Send(batch.Detach(), 2));
        // The one behind it goes in any case.
        Assert.Equal(isSent ? [Frame(length, 1), Frame(60, 2)] : [Frame(60, 2)], card.TakeAll());
        Assert.Equal((NetBatchKind.Sent, isSent ? 2 : 1), card.Next().Head);
        Assert.Equal(isSent ? 0UL : 1UL, card.Session.Refused);
    }

    /// <summary>A table that anybody may have written: what is read is inside the batch and behind the table, or nothing.</summary>
    [Fact]
    public void NothingInATableIsBelieved()
    {
        var random = new Random(86);
        var live = PageBuffer.Live;
        var into = new byte[4000];
        var read = 0;
        uint[] places = [0, 1, 2047, 2048, 2049, 4095, 4096, 8191, 8192, 8193, 0x7FFF_FFFF, 0x8000_0000, uint.MaxValue - 13, uint.MaxValue];
        for (var i = 0; i < 40_000; i++)
        {
            var pages = PageBuffer.Allocate(2, out _);
            var bytes = new byte[8192];
            random.NextBytes(bytes.AsSpan(2048));
            var (at, length) = (Pick(), Pick());
            BitConverter.TryWriteBytes(bytes, at);
            BitConverter.TryWriteBytes(bytes.AsSpan(4), length);
            pages.Write(0, bytes);
            var batch = NetBatch.Open(pages.Detach(), 1, out _)!;
            var isRight = at >= 2048 && length is >= 14 and <= 4000 && (ulong)at + length <= 8192;
            Assert.Equal(isRight, batch.TryRead(0, into, out var frame));
            if (isRight)
            {
                read++;
                Assert.Equal(bytes.AsSpan((int)at, (int)length), into.AsSpan(0, frame.Length));
            }

            Assert.False(batch.TryRead(1, into, out _));
            batch.Close();
        }

        Assert.InRange(read, 1000, 39_000);
        Assert.Equal(live, PageBuffer.Live);

        uint Pick() => random.Next(3) switch { 0 => places[random.Next(places.Length)], 1 => (uint)random.Next(9000), _ => (uint)random.Next(14, 3000) };
    }

    /// <summary>Client and driver take turns at random: every frame comes once, in order, or was counted as dropped.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void NoFrameIsLostOrTwice(int seed)
    {
        var random = new Random(seed);
        using var card = new Card();
        var (toSend, toReceive) = (new Queue<byte[]>(), new Queue<byte[]>());
        var (sending, receiving, dropped) = (0, 0, 0UL);
        var into = new byte[card.Session.MostBytes];
        for (var i = 0; i < 20_000; i++)
        {
            switch (random.Next(6))
            {
                case 0 when sending < INetDevice.MaxBatches:
                    var frames = Enumerable.Range(0, random.Next(40)).Select(_ => Frame(random.Next(14, 1515), random.Next())).ToArray();
                    card.Send(frames);
                    sending++;
                    foreach (var frame in frames)
                        toSend.Enqueue(frame);
                    break;
                case 1 when receiving < INetDevice.MaxBatches:
                    card.GiveMemory(random.Next(1, BatchPages + 1));
                    receiving++;
                    break;
                case 2:
                    for (var n = random.Next(60); n > 0 && card.Session.TryTake(into, out var taken); n--)
                        Assert.Equal(toSend.Dequeue(), into.AsSpan(0, taken.Length));
                    break;
                case 3:
                    for (var n = random.Next(60); n > 0; n--)
                    {
                        var frame = Frame(random.Next(14, 1515), random.Next());
                        card.Session.Received(frame);
                        if (card.Session.Dropped == dropped)
                            toReceive.Enqueue(frame);
                        dropped = card.Session.Dropped;
                    }

                    break;
                case 4:
                    card.Session.EndReceiving();
                    break;
                case 5:
                    while (card.TryNext(out var head, out var got))
                    {
                        if (head.Kind == NetBatchKind.Sent)
                        {
                            sending--;
                            continue;
                        }

                        receiving--;
                        Assert.All(got, frame => Assert.Equal(toReceive.Dequeue(), frame));
                    }

                    break;
            }
        }

        card.Session.EndReceiving();
        while (card.Session.TryTake(into, out var last))
            Assert.Equal(toSend.Dequeue(), into.AsSpan(0, last.Length));
        while (card.TryNext(out _, out var rest))
            Assert.All(rest, frame => Assert.Equal(toReceive.Dequeue(), frame));
        Assert.Empty(toSend);
        Assert.Empty(toReceive);
        Assert.True(dropped > 0);
        Assert.Equal(0UL, card.Session.Refused);
    }

    /// <summary>A card with a client; at the end no memory may be left.</summary>
    private sealed class Card : IDisposable
    {
        private readonly int _live = PageBuffer.Live;
        private readonly Notification _changed = Notification.Create(out _);

        public Card(NetOffloads offloads = NetOffloads.None)
        {
            Session = new NetSession(NetSessionTests.Address, NetSessionTests.Mtu, offloads, () => Wakes++);
            Device = new NetDeviceProxy(HostIpc.Serve(new NetDeviceDispatcher(Session)));
            Assert.Equal(Status.InvalidArgument, Device.GetLink(out _, out _));
            Open();
        }

        public NetSession Session { get; }

        public NetDeviceProxy Device { get; }

        public int Wakes { get; private set; }

        public ulong Address { get; private set; }

        public uint Mtu { get; private set; }

        public NetOffloads Offloads { get; private set; }

        public void Open()
        {
            Assert.Equal(Status.Ok, Device.Open(_changed.ForSignalling(out _), 1, out var address, out var mtu, out var offloads));
            (Address, Mtu, Offloads) = (address, mtu, offloads);
        }

        public bool WasSignalled() => _changed.Poll(out _) == Status.Ok;

        public void Send(params byte[][] frames)
        {
            var batch = NetBatch.Allocate(BatchPages, out _)!;
            Assert.All(frames, frame => Assert.True(batch.TryAdd(frame, new NetFrame(frame.Length))));
            Assert.Equal(Status.Ok, Device.Send(batch.Detach(), (uint)frames.Length));
        }

        public void GiveMemory(int pages = BatchPages) => Assert.Equal(Status.Ok, Device.Receive(PageBuffer.Allocate(pages, out _).Detach()));

        public byte[][] TakeAll()
        {
            var all = new List<byte[]>();
            var into = new byte[Session.MostBytes];
            while (Session.TryTake(into, out var frame))
                all.Add(into[..frame.Length]);
            return [.. all];
        }

        public ((NetBatchKind Kind, int Count) Head, byte[][] Frames) Next()
        {
            Assert.True(TryNext(out var head, out var frames));
            return (head, frames);
        }

        public bool TryNext(out (NetBatchKind Kind, int Count) head, out byte[][] frames)
        {
            var status = Device.NextEnded(out var kind, out var count, out var memory);
            head = (kind, (int)count);
            frames = [];
            if (status == Status.WouldBlock)
                return false;
            Assert.Equal(Status.Ok, status);
            var batch = NetBatch.Open(memory, count, out _)!;
            if (kind == NetBatchKind.Received)
            {
                frames = [.. Enumerable.Range(0, batch.Count).Select(i =>
                {
                    var into = new byte[4096];
                    Assert.True(batch.TryRead(i, into, out var frame));
                    return into[..frame.Length];
                })];
            }

            batch.Close();
            return true;
        }

        public void Dispose()
        {
            Session.Stop();
            Assert.Equal(_live, PageBuffer.Live);
        }
    }
}
