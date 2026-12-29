using System.Buffers.Binary;
using DotKernel.Abi;
using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>The other side of a connection, each of whose segments the test writes itself.</summary>
internal sealed class TcpPeer
{
    public const uint First = 0xFFFFFF00;                   // so that the numbers wrap around soon
    public const ushort Port = 80;

    /// <summary>What the machine measures while the connection is opened.</summary>
    public const ulong RoundTrip = 40_000_000;

    private const uint Clock = 5_000_000;

    private readonly bool _hasOptions;

    public TcpPeer(bool hasOptions = true, int seed = 1)
    {
        _hasOptions = hasOptions;
        Bench = new StackBench(seed: seed);
        Bench.Stack.BeginPing(StackBench.Ip(StackBench.Peer), 1, Bench.Now, out _);
        Bench.Introduce(StackBench.Peer, StackBench.PeerCard);
        Bench.Pass(1);
        Bench.Sent();
    }

    public StackBench Bench { get; }

    public Tcp Tcp => Bench.Stack.Tcp;

    public TcpConnection Connection { get; private set; } = null!;

    public TcpEvents Events { get; set; }

    public ushort Theirs { get; private set; }

    /// <summary>The next that this side sends, and what it has of the other.</summary>
    public uint Sequence { get; set; } = First;

    public uint Received { get; set; }

    public uint Timestamp { get; set; } = Clock;

    public uint EchoedTimestamp { get; private set; }

    public static TcpPeer Connected(bool hasOptions = true, ushort window = 65535, byte scale = 0)
    {
        var peer = new TcpPeer(hasOptions);
        peer.Connection = peer.Tcp.Connect(StackBench.Ip(StackBench.Peer), Port, out var status)!;
        Assert.Equal(Status.Ok, status);
        peer.Watch();
        var synchronize = Assert.Single(peer.Take());
        Assert.Equal(TcpFlags.Synchronize, synchronize.Flags);
        peer.Theirs = synchronize.SourcePort;
        peer.Received = synchronize.Sequence + 1;
        peer.Sequence++;
        peer.Bench.Pass(RoundTrip);
        peer.Give(First, peer.Received, TcpFlags.Synchronize | TcpFlags.Acknowledge, [], window, peer.SynOptions(scale));
        Assert.Equal(TcpFlags.Acknowledge, Assert.Single(peer.Take()).Flags);
        Assert.False(peer.Connection.IsOpening);
        return peer;
    }

    public byte[] SynOptions(byte scale = 0) => _hasOptions ? [2, 4, 5, 180, 4, 2, 8, 10, .. Frames.Be32(Timestamp), .. Frames.Be32(EchoedTimestamp), 1, 3, 3, scale] : [2, 4, 5, 180];

    public byte[] Timestamps() => _hasOptions ? [1, 1, 8, 10, .. Frames.Be32(Timestamp), .. Frames.Be32(EchoedTimestamp)] : [];

    public void Watch() => Connection.Changed = events => Events |= events;

    /// <summary>Accepts what this side opened.</summary>
    public void Accepted(TcpListener listener)
    {
        Connection = listener.Take()!;
        Assert.NotNull(Connection);
        Watch();
    }

    /// <summary>A segment that fits, with data from where the last ended.</summary>
    public void Send(byte[] data, TcpFlags flags = TcpFlags.None, ushort window = 65535)
    {
        Give(Sequence, Received, TcpFlags.Acknowledge | flags, data, window);
        Sequence += (uint)data.Length + ((flags & TcpFlags.Finish) != 0 ? 1u : 0);
    }

    public void Acknowledge(uint upTo, ushort window = 65535, params uint[] selective)
    {
        Received = upTo;
        byte[] blocks = selective.Length == 0 ? [] : [1, 1, 5, (byte)(2 + (selective.Length * 4)), .. selective.SelectMany(Frames.Be32)];
        Give(Sequence, upTo, TcpFlags.Acknowledge, [], window, [.. Timestamps(), .. blocks]);
    }

    public void Give(uint sequence, uint acknowledgment, TcpFlags flags, byte[] data, ushort window = 65535, byte[]? options = null, ushort? from = null, ushort? to = null)
    {
        Bench.Receive(Frames.FromPeer(Frames.Ipv4(StackBench.Peer, StackBench.Own, 6,
            Frames.Tcp(StackBench.Peer, StackBench.Own, from ?? Port, to ?? Theirs, sequence, acknowledgment, flags, window, data, options ?? Timestamps()))));
    }

    /// <summary>What was sent since the last time, after the stack did what was due.</summary>
    public Segment[] Take()
    {
        Bench.Pass(0);
        var sent = Bench.Sent();
        if (sent.Any(frame => Frames.TypeOf(frame) == 0x0806))
        {
            Bench.Introduce(StackBench.Peer, StackBench.PeerCard);
            Bench.Pass(0);
            sent = [.. sent, .. Bench.Sent()];
        }

        return [.. sent.Where(frame => Frames.TypeOf(frame) == 0x0800 && frame[23] == 6).Select(Read)];
    }

    public Segment[] TakeAfter(ulong nanoseconds)
    {
        Bench.Pass(nanoseconds);
        return Take();
    }

    private Segment Read(byte[] frame)
    {
        var bytes = Frames.DataOf(frame, out var source, out var destination, out var fragment);
        Assert.Equal(0x4000, fragment);                     // no router may cut it
        var headerBytes = bytes[12] >> 4 << 2;
        var segment = new Segment(BinaryPrimitives.ReadUInt16BigEndian(bytes), BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2)), BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4)),
            BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8)), (TcpFlags)bytes[13], BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(14)), bytes[20..headerBytes], bytes[headerBytes..]);
        Assert.Equal(Frames.Tcp(source, destination, segment.SourcePort, segment.DestinationPort, segment.Sequence, segment.Acknowledgment, segment.Flags, segment.Window, segment.Data, segment.Options), bytes);
        if (segment.Option(8) is { } timestamps)
            EchoedTimestamp = BinaryPrimitives.ReadUInt32BigEndian(timestamps);
        return segment;
    }

    internal sealed record Segment(ushort SourcePort, ushort DestinationPort, uint Sequence, uint Acknowledgment, TcpFlags Flags, ushort Window, byte[] Options, byte[] Data)
    {
        public uint End => Sequence + (uint)Data.Length;

        /// <summary>The value of an option; null without it.</summary>
        public byte[]? Option(byte kind)
        {
            for (var at = 0; at < Options.Length && Options[at] != 0; at += Options[at] == 1 ? 1 : Options[at + 1])
            {
                if (Options[at] == kind)
                    return Options[(at + 2)..(at + Options[at + 1])];
            }

            return null;
        }

        /// <summary>The ranges it says it has ahead of others.</summary>
        public uint[] Selective => Option(5) is { } blocks ? [.. Enumerable.Range(0, blocks.Length / 4).Select(i => BinaryPrimitives.ReadUInt32BigEndian(blocks.AsSpan(i * 4)))] : [];
    }
}
