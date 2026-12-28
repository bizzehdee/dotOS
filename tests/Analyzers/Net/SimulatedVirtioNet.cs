using System.Buffers.Binary;
using DotKernel.Drivers;
using DotKernel.Drivers.Net;
using DotKernel.Sdk.Testing;

namespace DotKernel.Tests.Analyzers.Net;

/// <summary>A frame as the card got it, with what its header asked for.</summary>
internal sealed record SentFrame(byte[] Bytes, byte Flags, byte Segment, int HeaderLength, int SegmentBytes, int ChecksumStart, int ChecksumOffset);

/// <summary>A virtio network card (#87) from VIRTIO 1.2 §5.1: queue 0 receives, queue 1 sends.</summary>
internal sealed class SimulatedVirtioNet(HostMemory memory, ulong features, ushort queueSize = 256, int mtu = 1500)
    : SimulatedVirtioPci(memory, 1, 2, queueSize, features, Describe(mtu))
{
    public const ulong Checksum = 1UL << 0;
    public const ulong GuestChecksum = 1UL << 1;
    public const ulong MtuGiven = 1UL << 3;
    public const ulong HasAddress = 1UL << 5;
    public const ulong Segment4 = 1UL << 11;
    public const ulong Segment6 = 1UL << 12;
    public const ulong Status = 1UL << 16;
    public const ulong Usual = Checksum | GuestChecksum | MtuGiven | HasAddress | Segment4 | Segment6 | Status;
    public const ulong Address = 0x5634_1200_5452;

    private readonly Queue<byte[]> _arriving = [];

    public List<SentFrame> Sent { get; } = [];

    /// <summary>It keeps what it is to send.</summary>
    public bool Hangs { get; set; }

    /// <summary>In front of the next frames that arrive.</summary>
    public (byte Flags, byte Segment) Header { get; set; }

    /// <summary>Says of the next frame that only so many bytes were written.</summary>
    public int? Claims { get; set; }

    public int Waiting => _arriving.Count;

    public void Arrive(params byte[][] frames)
    {
        foreach (var frame in frames)
            _arriving.Enqueue(frame);
        Poll(0);
    }

    public void SetLink(bool isUp) => ChangeConfiguration(6, (ushort)(isUp ? 1 : 0));

    /// <summary>Sends what it kept.</summary>
    public void GoOn()
    {
        Hangs = false;
        Poll(1);
    }

    protected override bool Serve(int queue, IReadOnlyList<SimulatedSegment> segments, out int written)
    {
        written = 0;
        return queue == 0 ? Receive(segments, out written) : Send(segments);
    }

    private bool Receive(IReadOnlyList<SimulatedSegment> segments, out int written)
    {
        written = 0;
        if (_arriving.Count == 0)
            return false;
        if (segments.Any(each => !each.DeviceWrites))
            throw new InvalidOperationException("memory for a frame that the card may not write");
        byte[] all = [Header.Flags, Header.Segment, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, .. _arriving.Dequeue()];
        if (segments.Sum(each => each.Length) < 1526)
            throw new InvalidOperationException("less memory than §5.1.6.3.1 demands");
        foreach (var segment in segments)
        {
            var count = Math.Min(segment.Length, all.Length - written);
            all.AsSpan(written, count).CopyTo(Memory.At(segment.Address, segment.Length));
            written += count;
        }

        (written, Claims) = (Claims ?? written, null);
        return true;
    }

    private bool Send(IReadOnlyList<SimulatedSegment> segments)
    {
        if (Hangs)
            return false;
        var all = new List<byte>();
        foreach (var segment in segments)
        {
            if (segment.DeviceWrites)
                throw new InvalidOperationException("a frame to send that the card is to write");
            all.AddRange(Memory.At(segment.Address, segment.Length));
        }

        var header = all.Take(12).ToArray();
        if (Read(10) != 0)
            throw new InvalidOperationException("the number of buffers is not 0");
        Sent.Add(new SentFrame([.. all.Skip(12)], header[0], header[1], Read(2), Read(4), Read(6), Read(8)));
        return true;

        int Read(int at) => BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(at));
    }

    private static byte[] Describe(int mtu)
    {
        var all = new byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(all, Address);
        BinaryPrimitives.WriteUInt16LittleEndian(all.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(all.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(all.AsSpan(10), (ushort)mtu);
        return all;
    }
}
