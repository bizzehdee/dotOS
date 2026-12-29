#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// What a connection receives: puts it in order, and says how much more may come. Places are counted from the other side's SYN, which is 0, so
    /// they do not wrap around.
    /// </summary>
    internal sealed class TcpReceiver
    {
        public const int Capacity = 256 * 1024;

        /// <summary>How far the window is shifted: enough for the capacity.</summary>
        public const int Scale = 3;

        private readonly ChunkBuffer _buffer;
        private readonly RangeSet _ahead = new RangeSet();
        private uint _first;
        private long _read = 1;
        private long _edge = 1;                             // what the other side was told it may send up to
        private long _finish = long.MaxValue;
        private long _latest;                               // where the segment that came ahead of others last is

        public TcpReceiver(ChunkPool pool) => _buffer = new ChunkBuffer(pool, Capacity);

        /// <summary>The next byte to come.</summary>
        public long Next { get; private set; } = 1;

        /// <summary>The other side has sent all, and it is here.</summary>
        public bool IsFinished => Next > _finish;

        /// <summary>How much can be read.</summary>
        public int Available => (int)((IsFinished ? _finish : Next) - _read);

        public bool HasGap => _ahead.Count != 0;

        public uint NextSequence => _first + (uint)Next;

        /// <summary>The other side's SYN came.</summary>
        public void Begin(uint sequence)
        {
            _first = sequence;
            Next = 1;
            _edge = 1;
        }

        public long PlaceOf(uint sequence) => Next + (int)(sequence - NextSequence);

        /// <summary>Whether some of a segment is new and allowed (RFC 9293 §3.4), or it is where the next has to be, for its acknowledgment.</summary>
        public bool IsAcceptable(long at, int length) =>
            at == Next || (length == 0 ? at > Next && at < _edge : at < _edge && at + length > Next);

        /// <summary>Takes what is new of a segment.</summary>
        /// <returns>Whether the other side has to hear of it at once: something is missing, came twice, or is no longer missing.</returns>
        public bool Take(long at, ReadOnlySpan<byte> data, bool hasFinish)
        {
            if (IsFinished)
                return true;
            var end = at + data.Length;
            var isTooMuch = end > _edge;
            if (isTooMuch)
            {
                data = data.Slice(0, at >= _edge ? 0 : (int)(_edge - at));
                end = at + data.Length;
                hasFinish = false;
            }

            if (hasFinish && _finish == long.MaxValue)
                _finish = end;
            // Nothing can be behind the end.
            if (end > _finish)
                return true;
            var isOld = at < Next;
            if (isOld)
            {
                data = data.Slice((int)Math.Min(data.Length, Next - at));
                at = Next;
            }

            var hadGap = HasGap;
            if (data.Length != 0)
            {
                if (!_buffer.TryWrite(at, data))
                    return true;
                if (at != Next)
                {
                    _ahead.TryAdd(at, end);
                    _latest = at;
                    return true;
                }

                Next = end;
                if (hadGap && _ahead[0].From <= Next)
                {
                    Next = Math.Max(Next, _ahead[0].To);
                    _ahead.RemoveBefore(Next);
                }
            }

            if (Next == _finish)
                Next++;
            return hadGap || isOld || isTooMuch || IsFinished || at > Next;
        }

        public int Read(Span<byte> into)
        {
            var length = Math.Min(into.Length, Available);
            _buffer.Read(_read, into.Slice(0, length));
            _read += length;
            _buffer.Release(_read);
            return length;
        }

        /// <summary>Whether so much was read that the other side should hear of it (RFC 9293 §3.8.6.2.2): not for every few bytes.</summary>
        public bool HasNews(int segment, int shift) => !IsFinished && Next + WindowFor(shift) - _edge >= Math.Min(Capacity / 2, 2 * segment);

        /// <summary>The window for the next segment, not shifted; it never takes back what was allowed.</summary>
        public int Allow(int shift)
        {
            _edge = Math.Max(_edge, Next + WindowFor(shift));
            // Rounding must not make it less than it was.
            return (int)Math.Min((_edge - Next + (1L << shift) - 1) >> shift, ushort.MaxValue);
        }

        /// <summary>Writes the ranges that came ahead of others (RFC 2018 §4), the latest first; how many.</summary>
        public int WriteAhead(Span<byte> into, int most)
        {
            if (_ahead.Count == 0)
                return 0;
            var first = 0;
            for (var i = 0; i < _ahead.Count; i++)
            {
                if (_latest >= _ahead[i].From && _latest < _ahead[i].To)
                    first = i;
            }

            var count = 0;
            WriteRange(into, count++, _ahead[first]);
            for (var i = 0; i < _ahead.Count && count < most; i++)
            {
                if (i != first)
                    WriteRange(into, count++, _ahead[i]);
            }

            return count;
        }

        /// <summary>Throws away what was not read.</summary>
        public void Clear()
        {
            _read += Available;
            _buffer.Clear();
            _ahead.Clear();
        }

        // For what there is room, as far as the shifted number can say it.
        private long WindowFor(int shift) => Math.Min(Math.Max(0, _read + Capacity - Next) >> shift, ushort.MaxValue) << shift;

        private void WriteRange(Span<byte> into, int index, StreamRange range)
        {
            Be.Write32(into.Slice(index * TcpSegment.SackBlockBytes), _first + (uint)range.From);
            Be.Write32(into.Slice((index * TcpSegment.SackBlockBytes) + 4), _first + (uint)range.To);
        }
    }
}
