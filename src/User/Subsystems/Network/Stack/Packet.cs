#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A packet that is being made, from its data outwards: each protocol puts its header in front.</summary>
    internal sealed class Packet
    {
        /// <summary>The most data in a long segment: with its headers it fits a batch of the driver's.</summary>
        public const int MostLongData = 60 * 1024;

        private const int Bytes = 2048;
        private const int LongBytes = Headroom + MostLongData + 128;
        private const int Headroom = 128;                   // Ethernet, IPv6 and TCP with all its options

        private readonly byte[] _bytes;
        private int _start;
        private int _end;
        private int _summedFrom;

        /// <param name="isLong">For a segment that the card cuts.</param>
        public Packet(bool isLong)
        {
            IsLong = isLong;
            _bytes = new byte[isLong ? LongBytes : Bytes];
        }

        public bool IsLong { get; }

        /// <summary>
        /// The checksum of what is from <see cref="ChecksumStart"/> on is not there yet: its place has the sum of the pseudo-header. Somebody still
        /// has to finish it, the card or <see cref="FinishChecksum"/>.
        /// </summary>
        public bool NeedsChecksum { get; private set; }

        public int ChecksumStart => _summedFrom - _start;

        /// <summary>Where its place is, from <see cref="ChecksumStart"/> on.</summary>
        public int ChecksumOffset { get; private set; }

        /// <summary>The card is to cut the data into segments of so much; 0 when not.</summary>
        public int SegmentBytes { get; private set; }

        public ReadOnlySpan<byte> Content => _bytes.AsSpan(_start, _end - _start);

        public int Length => _end - _start;

        public void Clear()
        {
            _start = _end = Headroom;
            NeedsChecksum = false;
            SegmentBytes = 0;
        }

        /// <summary>To be called when what it holds so far is a whole segment with the sum of its pseudo-header.</summary>
        public void LeaveChecksum(int offset, int segmentBytes)
        {
            NeedsChecksum = true;
            _summedFrom = _start;
            ChecksumOffset = offset;
            SegmentBytes = segmentBytes;
        }

        public void FinishChecksum()
        {
            if (!NeedsChecksum)
                return;
            NeedsChecksum = false;
            var summed = _bytes.AsSpan(_summedFrom, _end - _summedFrom);
            Be.Write16(summed.Slice(ChecksumOffset), InternetChecksum.Of(summed));
        }

        /// <summary>Room for a header, with what was there before.</summary>
        public Span<byte> Prepend(int bytes)
        {
            _start -= bytes;
            return _bytes.AsSpan(_start, bytes);
        }

        public void Append(ReadOnlySpan<byte> data)
        {
            data.CopyTo(_bytes.AsSpan(_end));
            _end += data.Length;
        }

        /// <summary>Appends <paramref name="length"/> bytes from <paramref name="offset"/> on of two pieces that belong together.</summary>
        public void AppendPart(ReadOnlySpan<byte> start, ReadOnlySpan<byte> rest, int offset, int length)
        {
            var fromStart = offset < start.Length ? Math.Min(length, start.Length - offset) : 0;
            if (fromStart != 0)
                Append(start.Slice(offset, fromStart));
            if (length != fromStart)
                Append(rest.Slice(offset + fromStart - start.Length, length - fromStart));
        }
    }
}
