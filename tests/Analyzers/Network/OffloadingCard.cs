using DotKernel.NetworkSubsystem;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>What a card does to a packet that it was asked to finish: the checksum, and cutting a long segment into frames.</summary>
internal static class OffloadingCard
{
    private const int EthernetBytes = 14;

    public static IEnumerable<byte[]> Frames(Packet packet)
    {
        var frame = packet.Content.ToArray();
        if (!packet.NeedsChecksum)
            return [frame];
        var (tcp, place) = (packet.ChecksumStart, packet.ChecksumStart + packet.ChecksumOffset);
        if (packet.SegmentBytes == 0)
        {
            // What is in the place is part of the sum.
            Put16(frame, place, Network.Frames.Checksum(frame[tcp..]));
            return [frame];
        }

        return Cut(frame, tcp, place, packet.SegmentBytes);
    }

    private static IEnumerable<byte[]> Cut(byte[] frame, int tcp, int place, int segmentBytes)
    {
        var isV4 = frame[12] == 0x08;
        var headers = tcp + (frame[tcp + 12] >> 4 << 2);
        var total = frame.Length - headers;
        // The sum of the pseudo-header, whose length is that of the long segment.
        var addresses = Get16(frame, place) + (0xFFFF - (frame.Length - tcp));
        var sequence = ((uint)Get16(frame, tcp + 4) << 16) + (uint)Get16(frame, tcp + 6);
        for (var at = 0; at < total; at += segmentBytes)
        {
            var length = Math.Min(segmentBytes, total - at);
            byte[] one = [.. frame[..headers], .. frame.AsSpan(headers + at, length)];
            if (isV4)
            {
                Put16(one, EthernetBytes + 2, one.Length - EthernetBytes);
                Put16(one, EthernetBytes + 4, Get16(frame, EthernetBytes + 4) + (at / segmentBytes));
                Put16(one, EthernetBytes + 10, 0);
                Put16(one, EthernetBytes + 10, Network.Frames.Checksum(one[EthernetBytes..(EthernetBytes + 20)]));
            }
            else
            {
                Put16(one, EthernetBytes + 4, one.Length - EthernetBytes - 40);
            }

            Put16(one, tcp + 4, (int)((sequence + (uint)at) >> 16));
            Put16(one, tcp + 6, (int)((sequence + (uint)at) & 0xFFFF));
            if (at + length < total)
                one[tcp + 13] &= 0xF6;                      // FIN and PSH are for the last
            var sum = addresses + one.Length - tcp;
            sum = (sum & 0xFFFF) + (sum >> 16);
            Put16(one, place, (sum & 0xFFFF) + (sum >> 16));
            Put16(one, place, Network.Frames.Checksum(one[tcp..]));
            yield return one;
        }
    }

    private static int Get16(byte[] from, int at) => (from[at] << 8) | from[at + 1];

    private static void Put16(byte[] to, int at, int value) => (to[at], to[at + 1]) = ((byte)(value >> 8), (byte)value);
}
