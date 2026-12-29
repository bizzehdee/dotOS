#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// Makes segments. For a card that cuts long ones itself, data segments that follow each other are gathered into one (TSO): what a
    /// connection knows of each stays the same.
    /// </summary>
    internal sealed class TcpWriter
    {
        private const int MostSegment = 2048;
        private const TcpFlags AtTheEnd = TcpFlags.Push | TcpFlags.Finish;     // which a card puts only on the last

        private readonly Ip _ip;
        private readonly byte[] _header = new byte[TcpSegment.MostHeaderBytes];
        private readonly byte[] _data = new byte[Packet.MostLongData + MostSegment];

        // The one that is being gathered, whose data is at the start of _data.
        private readonly byte[] _heldHeader = new byte[TcpSegment.MostHeaderBytes];
        private TcpKey _heldKey;
        private uint _heldSequence;
        private uint _heldAcknowledgment;
        private TcpFlags _heldFlags;
        private int _heldWindow;
        private int _heldOptionBytes;
        private int _heldBytes;
        private int _heldSegment;                           // the data in each but the last; 0 when none is held
        private bool? _canSegment;                          // until the next flush

        public TcpWriter(Ip ip) => _ip = ip;

        /// <summary>Where the options go, to be written before <see cref="Send"/> or <see cref="Gather"/>.</summary>
        public Span<byte> Options => _header.AsSpan(TcpSegment.HeaderBytes);

        /// <summary>Where the data goes.</summary>
        public Span<byte> Data => _data.AsSpan(_heldBytes);

        /// <param name="optionBytes">Of <see cref="Options"/>, a multiple of 4.</param>
        public void Send(TcpKey key, uint sequence, uint acknowledgment, TcpFlags flags, int window, int optionBytes, int dataBytes)
        {
            Settle(dataBytes);
            Send(_header, key, sequence, acknowledgment, flags, window, optionBytes, dataBytes, 0);
        }

        /// <summary>Sends a segment together with those before it, if that can be; to be followed by <see cref="Flush"/>.</summary>
        public void Gather(TcpKey key, uint sequence, uint acknowledgment, TcpFlags flags, int window, int optionBytes, int dataBytes)
        {
            if (Continues(key, sequence, acknowledgment, flags, window, optionBytes, dataBytes))
            {
                _heldBytes += dataBytes;
                _heldFlags |= flags;
                return;
            }

            Settle(dataBytes);
            _canSegment ??= _ip.CanSegment(key.Remote);
            if (dataBytes == 0 || _canSegment == false)
            {
                Send(_header, key, sequence, acknowledgment, flags, window, optionBytes, dataBytes, 0);
                return;
            }

            _header.AsSpan().CopyTo(_heldHeader);
            _heldKey = key;
            _heldSequence = sequence;
            _heldAcknowledgment = acknowledgment;
            _heldFlags = flags;
            _heldWindow = window;
            _heldOptionBytes = optionBytes;
            _heldBytes = _heldSegment = dataBytes;
        }

        /// <summary>Has all that was gathered go out.</summary>
        public void Flush()
        {
            _canSegment = null;
            SendHeld();
        }

        private void SendHeld()
        {
            if (_heldSegment == 0)
                return;
            Send(_heldHeader, _heldKey, _heldSequence, _heldAcknowledgment, _heldFlags, _heldWindow, _heldOptionBytes, _heldBytes, _heldBytes > _heldSegment ? _heldSegment : 0);
            _heldBytes = _heldSegment = 0;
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

        // All but the last have the same length, and the same header but for the place.
        private bool Continues(TcpKey key, uint sequence, uint acknowledgment, TcpFlags flags, int window, int optionBytes, int dataBytes) =>
            dataBytes != 0 && dataBytes <= _heldSegment && _heldBytes % _heldSegment == 0 && _heldBytes + dataBytes <= Packet.MostLongData
            && key.Equals(_heldKey) && sequence == _heldSequence + (uint)_heldBytes && acknowledgment == _heldAcknowledgment && window == _heldWindow
            && (_heldFlags & AtTheEnd) == 0 && (flags & ~AtTheEnd) == _heldFlags && optionBytes == _heldOptionBytes
            && Options.Slice(0, optionBytes).SequenceEqual(_heldHeader.AsSpan(TcpSegment.HeaderBytes, optionBytes));

        // Sends what is held; the data of the next, behind it, comes to the start.
        private void Settle(int dataBytes)
        {
            var held = _heldBytes;
            SendHeld();
            if (held != 0)
                _data.AsSpan(held, dataBytes).CopyTo(_data);
        }

        private void Send(byte[] from, TcpKey key, uint sequence, uint acknowledgment, TcpFlags flags, int window, int optionBytes, int dataBytes, int segmentBytes)
        {
            var headerBytes = TcpSegment.HeaderBytes + optionBytes;
            var header = from.AsSpan(0, headerBytes);
            header.Slice(0, TcpSegment.HeaderBytes).Clear();
            Be.Write16(header, key.LocalPort);
            Be.Write16(header.Slice(2), key.RemotePort);
            Be.Write32(header.Slice(TcpSegment.SequenceAt), sequence);
            Be.Write32(header.Slice(TcpSegment.AcknowledgmentAt), acknowledgment);
            header[TcpSegment.LengthAt] = (byte)(headerBytes / 4 << 4);
            header[TcpSegment.FlagsAt] = (byte)flags;
            Be.Write16(header.Slice(TcpSegment.WindowAt), window);
            var addresses = InternetChecksum.OfAddresses(key.Local, key.Remote, Tcp.Protocol, headerBytes + dataBytes);
            Be.Write16(header.Slice(TcpSegment.ChecksumAt), (ushort)~InternetChecksum.Finish(addresses));
            // Without a way it is as if it was lost: there may be one again before the connection is given up.
            _ip.SendSegment(Tcp.Protocol, key.Local, key.Remote, header, _data.AsSpan(0, dataBytes), TcpSegment.ChecksumAt, segmentBytes);
        }
    }
}
