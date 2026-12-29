using DotKernel.Interfaces;
using DotKernel.NetworkSubsystem;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>A stack with one card, whose frames the test sees, and a clock that the test moves.</summary>
internal sealed class StackBench
{
    public static readonly byte[] Secret = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    public const ulong Second = 1_000_000_000;
    public const ulong OwnCard = 0x563412005452;            // 52:54:00:12:34:56
    public const ulong PeerCard = 0x010203005452;
    public const string Own = "192.0.2.10";
    public const string Peer = "192.0.2.20";
    public const string Gateway = "192.0.2.1";

    private readonly Random _random;
    private readonly RecordingLink _link;

    public StackBench(bool hasAddress = true, int seed = 1)
    {
        _random = new Random(seed);
        Stack = new NetworkStack(() => (ulong)_random.NextInt64(long.MinValue, long.MaxValue), Secret);
        _link = new RecordingLink(Stack.Packets);
        Card = Stack.AddInterface("card", OwnCard, 1500, _link)!;
        Stack.SetLink(Card, true, Now);
        if (hasAddress)
            Stack.SetAddress4(Card, Ip(Own), 24, Ip(Gateway));
    }

    public NetworkStack Stack { get; }

    public NetInterface Card { get; }

    public ulong Now { get; private set; } = 5 * Second;

    /// <summary>Packets that nobody gave back.</summary>
    public int Lost => Stack.Packets.InUse;

    public static IpAddress Ip(string text)
    {
        var bytes = System.Net.IPAddress.Parse(text).GetAddressBytes();
        return bytes.Length == 4 ? IpAddress.ReadV4(bytes) : IpAddress.ReadV6(bytes);
    }

    public void Receive(byte[] frame, bool isChecksumGood = false) => Stack.Receive(Card, frame, isChecksumGood, Now);

    /// <summary>The frames that were sent since the last time.</summary>
    public byte[][] Sent() => _link.Take();

    /// <summary>Moves the clock, and calls the stack each time it asked for.</summary>
    public void Pass(ulong nanoseconds)
    {
        var end = Now + nanoseconds;
        for (var next = Stack.NextDeadline(); next <= end; next = Stack.NextDeadline())
        {
            Now = Math.Max(Now, next);
            Stack.Tick(Now);
        }

        Now = end;
        Stack.Tick(Now);
    }

    /// <summary>As <see cref="Pass"/>, until something is sent.</summary>
    public byte[][] PassUntilSent(ulong most)
    {
        var end = Now + most;
        var sent = Sent();
        while (sent.Length == 0 && Stack.NextDeadline() <= end)
        {
            Now = Math.Max(Now, Stack.NextDeadline());
            Stack.Tick(Now);
            sent = Sent();
        }

        return sent;
    }

    /// <summary>Answers for <paramref name="address"/>, as somebody who was asked.</summary>
    public void Introduce(string address, ulong card) => Receive(Frames.Arp(2, card, address, OwnCard, Own));

    private sealed class RecordingLink(PacketPool packets) : ILink
    {
        private readonly List<byte[]> _frames = [];

        public NetOffloads Offloads => NetOffloads.None;

        public void Send(Packet packet)
        {
            _frames.Add(packet.Content.ToArray());
            packets.Return(packet);
        }

        public byte[][] Take()
        {
            byte[][] taken = [.. _frames];
            _frames.Clear();
            return taken;
        }
    }
}
