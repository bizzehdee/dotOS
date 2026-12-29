using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>TCP against itself (#88), over a wire that takes time and loses, repeats, reorders and damages frames. The clock is the test's.</summary>
public sealed class TcpWireTests
{
    private const ulong Second = StackBench.Second;
    private const ulong Millisecond = 1_000_000;

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(2, 0, 0, 0)]
    [InlineData(0, 10, 0, 0)]
    [InlineData(0, 0, 10, 0)]
    [InlineData(0, 0, 0, 5)]
    [InlineData(5, 5, 5, 5)]
    [InlineData(20, 0, 5, 0)]
    public void EverythingArrivesInOrderBothWays(int lost, int twice, int late, int damaged)
    {
        for (var seed = 1; seed <= 5; seed++)
        {
            foreach (var isV6 in new[] { false, true })
            {
                var wire = new Wire(seed, 10 * Millisecond) { Lost = lost, Twice = twice, Late = late, Damaged = damaged };
                Exchange(wire, isV6, 400_000, 150_000);
            }
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    [InlineData(5, 5)]
    public void EverythingArrivesWithoutAnyOptions(int lost, int late)
    {
        for (var seed = 1; seed <= 10; seed++)
            Exchange(new Wire(seed, 5 * Millisecond) { IsPlain = true, Lost = lost, Late = late, Twice = late }, isV6: seed % 2 == 0, 300_000, 200_000);
    }

    [Theory]
    [InlineData(NetOffloads.SendChecksum, 0)]
    [InlineData(NetOffloads.SendChecksum | NetOffloads.Segment4 | NetOffloads.Segment6, 0)]
    [InlineData(NetOffloads.SendChecksum | NetOffloads.Segment4 | NetOffloads.Segment6, 5)]
    public void CardsCanFinishTheWork(NetOffloads offloads, int amiss)
    {
        for (var seed = 1; seed <= 10; seed++)
        {
            var wire = new Wire(seed, 5 * Millisecond) { Offloads = offloads, Lost = amiss, Late = amiss, Damaged = amiss, IsPlain = seed % 5 == 0 };
            Exchange(wire, isV6: seed % 2 == 0, 400_000, 150_000);
            Assert.Equal((offloads & NetOffloads.Segment4) != 0, wire.LongPackets != 0);
        }
    }

    [Fact]
    public void ALongFastWayIsUsedWell()
    {
        var wire = new Wire(1, 20 * Millisecond) { BytesPerSecond = 125_000_000 };
        // 256 KiB in each 40 ms are 6.5 MB in a second.
        Assert.InRange(Exchange(wire, isV6: false, 20_000_000, 0), 3, 4);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(20)]
    public void ANarrowWayIsSharedWithoutMuchLoss(int queued)
    {
        // 10 Mbit/s with room for so many frames: whoever sends has to find out how much passes.
        var wire = new Wire(1, 10 * Millisecond) { BytesPerSecond = 1_250_000, MostQueued = queued };
        var used = 10_000_000 / 1.25e6 / Exchange(wire, isV6: false, 10_000_000, 0);
        Assert.InRange(used, 0.75, 1.0);
        Assert.InRange(wire.Dropped, 1, 500);
    }

    [Fact]
    public void AProgramThatReadsSlowlyLosesNothing()
    {
        var wire = new Wire(1, Millisecond);
        var (from, to) = Connect(wire, isV6: false);
        var data = Frames.Bytes(1_000_000);
        var (written, read, buffer) = (0, new List<byte>(), new byte[3000]);
        while (read.Count < data.Length)
        {
            written += from.Write(data.AsSpan(written));
            wire.Pass(5 * Millisecond);
            read.AddRange(buffer[..to.Read(buffer)]);
        }

        Assert.Equal(data, read);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    [InlineData(false, 3)]
    public void WindowsCloseAndOpenBothWays(bool isPlain, int lost)
    {
        for (var seed = 1; seed <= 25; seed++)
        {
            var random = new Random(seed);
            var wire = new Wire(seed, (ulong)random.Next(1, 3000) * 1000) { IsPlain = isPlain, Lost = lost, Late = lost };
            var (left, right) = Connect(wire, isV6: false);
            var data = Frames.Bytes(1_000_000);
            var (sent, got) = (new[] { 0, 0 }, new[] { new List<byte>(), [] });
            TcpConnection[] ends = [left, right];
            var buffer = new byte[65536];
            for (var i = 0; got[0].Count < data.Length || got[1].Count < data.Length; i++)
            {
                Assert.True(i < 1_000_000 && left.Failure == Status.Ok && right.Failure == Status.Ok, $"seed {seed}: {got[0].Count}, {got[1].Count}, {left.Failure}, {right.Failure}");
                var end = random.Next(2);
                if (random.Next(2) == 0)
                    sent[end] += ends[end].Write(data.AsSpan(sent[end], Math.Min(data.Length - sent[end], random.Next(1, 65536))));
                else
                    got[end].AddRange(buffer[..ends[end].Read(buffer.AsSpan(0, random.Next(1, 65536)))]);
                wire.Pass((ulong)random.Next(2_000_000));
                if (random.Next(50) == 0)
                    wire.Pass((ulong)random.Next(200_000_000));
            }

            Assert.True(data.AsSpan().SequenceEqual(got[0].ToArray()) && data.AsSpan().SequenceEqual(got[1].ToArray()));
        }
    }

    [Fact]
    public void BothSidesCanOpenAndFinishAtOnce()
    {
        var wire = new Wire(1, Millisecond);
        var (left, right) = Connect(wire, isV6: true);
        left.Write([1]);
        right.Write([2]);
        left.Finish();
        right.Finish();
        wire.Pass(Second);
        Assert.Equal((1, true, 1, true), (left.Available, left.IsReceivingDone, right.Available, right.IsReceivingDone));
        wire.Pass(60 * Second);
        Assert.Equal((Status.Ok, Status.Ok), (left.Failure, right.Failure));
        Assert.Equal((0, 0), (wire.Left.Tcp.Count, wire.Right.Tcp.Count));
    }

    [Fact]
    public void AMachineTalksToItself()
    {
        var bench = new StackBench();
        foreach (var address in new[] { IpAddress.Loopback4, IpAddress.Loopback6, StackBench.Ip(StackBench.Own) })
        {
            var listener = bench.Stack.Tcp.Listen(address, 80, () => { }, out _)!;
            var from = bench.Stack.Tcp.Connect(address, 80, out _)!;
            bench.Pass(Millisecond);
            var to = listener.Take()!;
            var data = Frames.Bytes(500_000);
            var (written, read, buffer) = (0, new List<byte>(), new byte[65536]);
            for (var i = 0; i < 1000 && read.Count < data.Length; i++)
            {
                written += from.Write(data.AsSpan(written));
                bench.Pass(Millisecond);
                read.AddRange(buffer[..to.Read(buffer)]);
            }

            Assert.Equal(data, read);
            bench.Stack.Tcp.Close(listener);
            to.Abort();
            bench.Pass(Second);
        }

        Assert.Empty(bench.Sent());
        Assert.Equal((0, 0), (bench.Lost, bench.Stack.Tcp.ChunksInUse));
    }

    [Fact]
    public void DamagedSegmentsDoNoHarm()
    {
        // Every segment of an exchange, changed somewhere and with a right checksum, at each side besides the real one.
        for (var seed = 1; seed <= 20; seed++)
        {
            var wire = new Wire(seed, Millisecond);
            var (from, to) = Connect(wire, isV6: seed % 2 == 0);
            wire.Forged = 50;
            var buffer = new byte[65536];
            for (var i = 0; i < 300; i++)
            {
                from.Write(new byte[5000]);
                to.Write(new byte[500]);
                wire.Pass(3 * Millisecond);
                to.Read(buffer);
                from.Read(buffer);
            }

            from.Abandon();
            to.Abandon();
            wire.Left.Tcp.Touch(from);
            wire.Right.Tcp.Touch(to);
            wire.Forged = 0;
            wire.Pass(300 * Second);
            Assert.Equal((0, 0, 0, 0), (wire.Left.Tcp.Count, wire.Right.Tcp.Count, wire.Left.Tcp.ChunksInUse, wire.Right.Tcp.ChunksInUse));
            Assert.Equal((0, 0), (wire.Left.Packets.InUse, wire.Right.Packets.InUse));
        }
    }

    private static double Exchange(Wire wire, bool isV6, int forth, int back)
    {
        var (from, to) = Connect(wire, isV6);
        var began = wire.Now;
        var (first, second) = (Frames.Bytes(forth, 1), Frames.Bytes(back, 2));
        var (sentForth, sentBack, readForth, readBack) = (0, 0, new List<byte>(), new List<byte>());
        var buffer = new byte[65536];
        var ends = wire.Now + (600 * Second);
        while (!to.IsReceivingDone || !from.IsReceivingDone || to.Available + from.Available != 0)
        {
            Assert.True(wire.Now < ends && from.Failure == Status.Ok && to.Failure == Status.Ok, $"{readForth.Count} and {readBack.Count} bytes, {from.Failure}, {to.Failure}");
            sentForth += from.Write(first.AsSpan(sentForth));
            sentBack += to.Write(second.AsSpan(sentBack));
            if (sentForth == forth)
                from.Finish();
            if (sentBack == back)
                to.Finish();
            wire.Pass(Millisecond);
            readForth.AddRange(buffer[..to.Read(buffer)]);
            readBack.AddRange(buffer[..from.Read(buffer)]);
        }

        var seconds = (wire.Now - began) / 1e9;
        Assert.Equal(first, readForth);
        Assert.Equal(second, readBack);
        wire.Pass(200 * Second);
        Assert.Equal((Status.Ok, 0, 0), (from.Failure, wire.Left.Tcp.Count, wire.Right.Tcp.Count));
        Assert.Equal((0, 0), (wire.Left.Tcp.ChunksInUse, wire.Right.Tcp.ChunksInUse));
        Assert.Equal((0, 0), (wire.Left.Packets.InUse, wire.Right.Packets.InUse));
        return seconds;
    }

    private static (TcpConnection From, TcpConnection To) Connect(Wire wire, bool isV6)
    {
        var listener = wire.Right.Tcp.Listen(isV6 ? IpAddress.Any6 : IpAddress.Any4, 80, () => { }, out _)!;
        var from = wire.Left.Tcp.Connect(StackBench.Ip(isV6 ? Wire.Right6 : Wire.Right4), 80, out _)!;
        TcpConnection? to = null;
        for (var i = 0; i < 100_000 && to == null; i++)
        {
            wire.Pass(Millisecond);
            to = listener.Take();
        }

        Assert.NotNull(to);
        wire.Right.Tcp.Close(listener);
        return (from, to);
    }

    /// <summary>Two machines and what is between them.</summary>
    private sealed class Wire
    {
        public const string Left4 = "192.0.2.1";
        public const string Right4 = "192.0.2.2";
        public const string Left6 = "2001:db8::1";
        public const string Right6 = "2001:db8::2";

        private readonly Random _random;
        private readonly ulong _delay;
        private readonly PriorityQueue<(bool IsForLeft, byte[] Frame), (ulong, int)> _travelling = new();
        private readonly ulong[] _busyUntil = new ulong[2];
        private readonly NetInterface[] _cards = new NetInterface[2];
        private int _count;

        public Wire(int seed, ulong delay)
        {
            _random = new Random(seed);
            _delay = delay;
            Left = Make(0, 0x010000005452, Left4, Left6);
            Right = Make(1, 0x020000005452, Right4, Right6);
        }

        public NetworkStack Left { get; }

        public NetworkStack Right { get; }

        public ulong Now { get; private set; } = 5 * Second;

        /// <summary>Of the cards at both ends.</summary>
        public NetOffloads Offloads { get; init; }

        public int LongPackets { get; private set; }

        /// <summary>Neither side hears what the other can do beyond the first TCP.</summary>
        public bool IsPlain { get; init; }

        /// <summary>In a hundred frames.</summary>
        public int Lost { get; init; }

        public int Twice { get; init; }

        public int Late { get; init; }

        public int Damaged { get; init; }

        public int Forged { get; set; }

        /// <summary>0 for no limit.</summary>
        public ulong BytesPerSecond { get; init; }

        public int MostQueued { get; init; } = int.MaxValue;

        public int Dropped { get; private set; }

        public void Pass(ulong nanoseconds)
        {
            var end = Now + nanoseconds;
            Left.Tick(Now);
            Right.Tick(Now);
            while (true)
            {
                var next = Math.Min(Left.NextDeadline(), Right.NextDeadline());
                if (_travelling.TryPeek(out _, out var first))
                    next = Math.Min(next, first.Item1);
                if (next > end)
                    break;
                Now = Math.Max(Now, next);
                while (_travelling.TryPeek(out var one, out first) && first.Item1 <= Now)
                {
                    _travelling.Dequeue();
                    (one.IsForLeft ? Left : Right).Receive(_cards[one.IsForLeft ? 0 : 1], one.Frame, false, Now);
                }

                Left.Tick(Now);
                Right.Tick(Now);
            }

            Now = end;
        }

        private NetworkStack Make(int side, ulong card, string address4, string address6)
        {
            var stack = new NetworkStack(() => (ulong)_random.NextInt64(long.MinValue, long.MaxValue), StackBench.Secret);
            var added = stack.AddInterface("card", card, 1500, new End(this, side, stack.Packets))!;
            _cards[side] = added;
            stack.SetLink(added, true, Now);
            stack.SetAddress4(added, StackBench.Ip(address4), 24, IpAddress.Any4);
            var prefix = IpPrefix.OfV6(StackBench.Ip(address6), 64);
            added.Add(new InterfaceAddress(StackBench.Ip(address6), prefix));
            stack.Routes.TryAdd(new Route(prefix, added, IpAddress.Any6));
            return stack;
        }

        private bool Happens(int inAHundred) => _random.Next(100) < inAHundred;

        private void Carry(int from, byte[] frame)
        {
            var start = Math.Max(Now, _busyUntil[from]);
            if (BytesPerSecond != 0)
            {
                var time = (ulong)frame.Length * Second / BytesPerSecond;
                if ((start - Now) / Math.Max(time, 1) >= (ulong)MostQueued)
                {
                    Dropped++;
                    return;
                }

                _busyUntil[from] = start + time;
            }

            // Without neighbours nothing works, and that they are asked again is tested elsewhere.
            var isTcp = frame[12] == 0x08 ? frame[23] == 6 : frame[20] == 6;
            if (isTcp && IsPlain)
                frame = WithoutOptions(frame);
            if (isTcp && Happens(Forged))
                Put(from, start, Forge(frame));
            if (isTcp && Happens(Lost))
                return;
            if (isTcp && Happens(Twice))
                Put(from, start + (ulong)_random.Next(5_000_000), frame);
            if (isTcp && Happens(Damaged))
            {
                frame = [.. frame];
                frame[_random.Next(frame[12] == 0x08 ? 34 : 54, frame.Length)] ^= (byte)(1 << _random.Next(8));
            }

            Put(from, start + (isTcp && Happens(Late) ? (ulong)_random.Next(30_000_000) : 0), frame);
        }

        private void Put(int from, ulong at, byte[] frame) => _travelling.Enqueue((from == 1, frame), (at + _delay, _count++));

        // Somebody who sees all of it writes something else into it.
        private byte[] Forge(byte[] frame)
        {
            byte[] forged = [.. frame];
            var isV4 = frame[12] == 0x08;
            var at = isV4 ? 34 : 54;
            for (var n = _random.Next(3); n >= 0; n--)
                forged[_random.Next(at + 4, Math.Min(forged.Length, at + 60))] = (byte)_random.Next(256);
            PutChecksum(forged, isV4, at);
            return forged;
        }

        private static byte[] WithoutOptions(byte[] frame)
        {
            byte[] plain = [.. frame];
            var isV4 = frame[12] == 0x08;
            var at = isV4 ? 34 : 54;
            // The first is the segment's length in a SYN, which stays.
            for (var i = at + ((frame[at + 13] & 2) != 0 ? 24 : 20); i < at + (frame[at + 12] >> 4 << 2); i++)
                plain[i] = 1;
            PutChecksum(plain, isV4, at);
            return plain;
        }

        private static void PutChecksum(byte[] forged, bool isV4, int at)
        {
            forged[at + 16] = forged[at + 17] = 0;
            byte[] addresses = isV4 ? forged[26..34] : forged[22..54];
            var length = forged.Length - at;
            var sum = Frames.Checksum([.. addresses, 0, 6, (byte)(length >> 8), (byte)length, .. forged[at..]]);
            (forged[at + 16], forged[at + 17]) = ((byte)(sum >> 8), (byte)sum);
        }

        private sealed class End(Wire wire, int side, PacketPool packets) : ILink
        {
            public NetOffloads Offloads => wire.Offloads;

            public void Send(Packet packet)
            {
                wire.LongPackets += packet.SegmentBytes != 0 ? 1 : 0;
                foreach (var frame in OffloadingCard.Frames(packet))
                    wire.Carry(side, frame);
                packets.Return(packet);
            }
        }
    }
}
