#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>Makes segments.</summary>
    internal sealed class TcpWriter
    {
        private readonly Ip _ip;
        private readonly byte[] _header = new byte[TcpSegment.MostHeaderBytes];
        private readonly byte[] _data = new byte[2048];

        public TcpWriter(Ip ip) => _ip = ip;

        /// <summary>Where the options go, to be written before <see cref="Send"/>.</summary>
        public Span<byte> Options => _header.AsSpan(TcpSegment.HeaderBytes);

        /// <summary>Where the data goes.</summary>
        public Span<byte> Data => _data.AsSpan();

        /// <param name="optionBytes">Of <see cref="Options"/>, a multiple of 4.</param>
        public void Send(TcpKey key, uint sequence, uint acknowledgment, TcpFlags flags, int window, int optionBytes, int dataBytes)
        {
            var headerBytes = TcpSegment.HeaderBytes + optionBytes;
            var header = _header.AsSpan(0, headerBytes);
            header.Slice(0, TcpSegment.HeaderBytes).Clear();
            Be.Write16(header, key.LocalPort);
            Be.Write16(header.Slice(2), key.RemotePort);
            Be.Write32(header.Slice(TcpSegment.SequenceAt), sequence);
            Be.Write32(header.Slice(TcpSegment.AcknowledgmentAt), acknowledgment);
            header[TcpSegment.LengthAt] = (byte)(headerBytes / 4 << 4);
            header[TcpSegment.FlagsAt] = (byte)flags;
            Be.Write16(header.Slice(TcpSegment.WindowAt), window);
            var data = _data.AsSpan(0, dataBytes);
            var sum = InternetChecksum.Add(InternetChecksum.OfAddresses(key.Local, key.Remote, Tcp.Protocol, headerBytes + dataBytes), header);
            Be.Write16(header.Slice(TcpSegment.ChecksumAt), InternetChecksum.Finish(InternetChecksum.Add(sum, data)));
            // Without a way it is as if it was lost: there may be one again before the connection is given up.
            _ip.SendWhole(Tcp.Protocol, key.Local, key.Remote, header, data);
        }

        /// <summary>Refuses a segment that belongs to nothing here (RFC 9293 §3.5.2).</summary>
        public void Refuse(in TcpSegment segment)
        {
            if (segment.Has(TcpFlags.Reset))
                return;
            var key = new TcpKey(segment.Destination, segment.DestinationPort, segment.Source, segment.SourcePort);
            if (segment.Has(TcpFlags.Acknowledge))
                Send(key, segment.Acknowledgment, 0, TcpFlags.Reset, 0, 0, 0);
            else
                Send(key, 0, segment.Sequence + (uint)segment.Length, TcpFlags.Reset | TcpFlags.Acknowledge, 0, 0, 0);
        }
    }
}
