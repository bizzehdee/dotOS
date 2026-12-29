#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    [Flags]
    internal enum TcpFlags : byte
    {
        None = 0,
        Finish = 1 << 0,
        Synchronize = 1 << 1,
        Reset = 1 << 2,
        Push = 1 << 3,
        Acknowledge = 1 << 4,
    }

    /// <summary>A segment that arrived, its checksum right. Urgent data is taken as any other (RFC 6093 advises against using it).</summary>
    internal ref struct TcpSegment
    {
        public const int HeaderBytes = 20;
        public const int MostHeaderBytes = 60;
        public const int SequenceAt = 4;
        public const int AcknowledgmentAt = 8;
        public const int LengthAt = 12;
        public const int FlagsAt = 13;
        public const int WindowAt = 14;
        public const int ChecksumAt = 16;

        public const byte EndOption = 0;
        public const byte NoOption = 1;
        public const byte MssOption = 2;
        public const byte ScaleOption = 3;
        public const byte SackAllowedOption = 4;
        public const byte SackOption = 5;
        public const byte TimestampOption = 8;
        public const int TimestampBytes = 10;
        public const int SackBlockBytes = 8;

        private const int MostScale = 14;

        public IpAddress Source;
        public IpAddress Destination;
        public ushort SourcePort;
        public ushort DestinationPort;
        public uint Sequence;
        public uint Acknowledgment;
        public TcpFlags Flags;

        /// <summary>As it is there, not scaled.</summary>
        public int Window;
        public ReadOnlySpan<byte> Data;

        /// <summary>0 when it does not say.</summary>
        public int Mss;

        /// <summary>-1 when it does not say.</summary>
        public int Scale;
        public bool IsSackAllowed;
        public bool HasTimestamps;
        public uint Timestamp;
        public uint TimestampEcho;

        /// <summary>Pairs of sequence numbers.</summary>
        public ReadOnlySpan<byte> SackBlocks;

        /// <summary>How many sequence numbers it takes.</summary>
        public int Length => Data.Length + (Has(TcpFlags.Synchronize) ? 1 : 0) + (Has(TcpFlags.Finish) ? 1 : 0);

        public bool Has(TcpFlags flag) => (Flags & flag) != 0;

        public static bool TryRead(in Datagram datagram, out TcpSegment segment)
        {
            segment = default;
            var bytes = datagram.Data;
            if (bytes.Length < HeaderBytes)
                return false;
            var headerBytes = (bytes[LengthAt] >> 4) * 4;
            if (headerBytes < HeaderBytes || headerBytes > bytes.Length || (!datagram.IsChecksumGood
                && InternetChecksum.Finish(InternetChecksum.Add(InternetChecksum.OfAddresses(datagram.Source, datagram.Destination, Tcp.Protocol, bytes.Length), bytes)) != 0))
                return false;
            segment.Source = datagram.Source;
            segment.Destination = datagram.Destination;
            segment.SourcePort = Be.Read16(bytes);
            segment.DestinationPort = Be.Read16(bytes.Slice(2));
            segment.Sequence = Be.Read32(bytes.Slice(SequenceAt));
            segment.Acknowledgment = Be.Read32(bytes.Slice(AcknowledgmentAt));
            segment.Flags = (TcpFlags)(bytes[FlagsAt] & 0x1F);
            segment.Window = Be.Read16(bytes.Slice(WindowAt));
            segment.Data = bytes.Slice(headerBytes);
            segment.Scale = -1;
            segment.ReadOptions(bytes.Slice(HeaderBytes, headerBytes - HeaderBytes));
            return segment.SourcePort != 0 && segment.DestinationPort != 0;
        }

        // What makes no sense is passed over, as RFC 9293 §3.2 asks.
        private void ReadOptions(ReadOnlySpan<byte> options)
        {
            while (options.Length != 0 && options[0] != EndOption)
            {
                if (options[0] == NoOption)
                {
                    options = options.Slice(1);
                    continue;
                }

                if (options.Length < 2 || options[1] < 2 || options[1] > options.Length)
                    return;
                var length = options[1];
                var value = options.Slice(2, length - 2);
                switch (options[0])
                {
                    case MssOption when value.Length == 2:
                        Mss = Be.Read16(value);
                        break;
                    case ScaleOption when value.Length == 1:
                        Scale = Math.Min((int)value[0], MostScale);
                        break;
                    case SackAllowedOption when value.Length == 0:
                        IsSackAllowed = true;
                        break;
                    case SackOption when value.Length % SackBlockBytes == 0:
                        SackBlocks = value;
                        break;
                    case TimestampOption when value.Length == TimestampBytes - 2:
                        HasTimestamps = true;
                        Timestamp = Be.Read32(value);
                        TimestampEcho = Be.Read32(value.Slice(4));
                        break;
                }

                options = options.Slice(length);
            }
        }
    }
}
