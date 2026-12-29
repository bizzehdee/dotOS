#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    internal enum SentState : byte
    {
        Travelling,
        Lost,

        /// <summary>The other side has it, but something before it is missing.</summary>
        Arrived,
    }

    /// <summary>A part of the stream as it was last sent in one segment.</summary>
    internal struct SentSegment
    {
        public long From;
        public long To;
        public ulong SentAt;
        public SentState State;
        public bool IsRepeated;

        public readonly long Length => To - From;
    }

    /// <summary>
    /// What was sent and not acknowledged, in order, and which of it was lost (RACK, RFC 8985): what was sent before something that arrived, and
    /// did not arrive by the time it should have. So a segment that was lost again is found too.
    /// </summary>
    internal sealed class SentSegments
    {
        private const int Most = 1024;
        private const int ArrivedOfLoss = 3;
        private const ulong ClockTick = StackState.Millisecond;
        private const ulong LeastRoundTripLife = 300 * StackState.Second;

        private readonly List<SentSegment> _segments = new List<SentSegment>();
        private int _arrived;
        private int _lost;

        // Of those that arrived, the one that was sent last.
        private ulong _latestSentAt;
        private long _latestTo;
        private ulong _latestRoundTrip;
        private long _farthest;
        private bool _isReordered;
        private ulong _leastRoundTrip = StackState.Never;
        private ulong _leastRoundTripAt;

        /// <summary>Bytes that are thought to be on their way.</summary>
        public long Travelling { get; private set; }

        public int Count => _segments.Count;

        public bool IsFull => _segments.Count == Most;

        public bool HasArrived => _arrived != 0;

        /// <summary>When something may turn out to be lost without anything more arriving.</summary>
        public ulong Deadline { get; private set; } = StackState.Never;

        public SentSegment Last => _segments[_segments.Count - 1];

        public void Add(long from, long to, ulong now)
        {
            _segments.Add(new SentSegment { From = from, To = to, SentAt = now });
            Travelling += to - from;
        }

        /// <summary>The first that was lost, up to <paramref name="most"/> bytes of it; false when there is none.</summary>
        public bool TryFindLost(int most, out long from, out int length)
        {
            from = 0;
            length = 0;
            if (_lost == 0)
                return false;
            var index = _segments.FindIndex(segment => segment.State == SentState.Lost);
            from = _segments[index].From;
            length = (int)Math.Min(_segments[index].Length, most);
            return true;
        }

        /// <summary>That much from there on was sent again.</summary>
        public void Repeat(long from, int length, ulong now)
        {
            var index = _segments.FindIndex(segment => segment.From == from);
            var segment = _segments[index];
            if (segment.Length > length)
            {
                // The way takes only shorter ones now.
                var rest = segment;
                rest.From = segment.To = from + length;
                _segments.Insert(index + 1, rest);
                _lost += rest.State == SentState.Lost ? 1 : 0;
            }

            if (segment.State == SentState.Lost)
            {
                _lost--;
                Travelling += length;
            }

            segment.State = SentState.Travelling;
            segment.IsRepeated = true;
            segment.SentAt = now;
            _segments[index] = segment;
        }

        /// <summary>Everything before <paramref name="until"/> has arrived.</summary>
        /// <param name="echoed">As <see cref="TcpSender.Receive"/> has it.</param>
        public void Acknowledge(long until, ulong now, ulong echoed)
        {
            var count = 0;
            for (; count < _segments.Count && _segments[count].To <= until; count++)
            {
                var segment = _segments[count];
                // By its timestamp the answer can be to the one that was sent first.
                var isAmbiguous = segment.IsRepeated && echoed != StackState.Never && echoed > now - segment.SentAt + ClockTick;
                if (segment.State != SentState.Arrived)
                    Deliver(segment, now, isAmbiguous);
                Drop(segment);
            }

            _segments.RemoveRange(0, count);
            if (_segments.Count == 0 || _segments[0].From >= until)
                return;
            var first = _segments[0];
            if (first.State == SentState.Travelling)
                Travelling -= until - first.From;
            first.From = until;
            _segments[0] = first;
        }

        /// <summary>The other side has a range ahead of others. Segments that are only partly in it count as not there.</summary>
        /// <returns>Whether that is new.</returns>
        public bool Arrive(long from, long to, ulong now)
        {
            var isNew = false;
            for (var i = 0; i < _segments.Count && _segments[i].From < to; i++)
            {
                var segment = _segments[i];
                if (segment.From < from || segment.To > to || segment.State == SentState.Arrived)
                    continue;
                isNew = true;
                Deliver(segment, now, isAmbiguous: false);
                Drop(segment);
                segment.State = SentState.Arrived;
                _segments[i] = segment;
                _arrived++;
            }

            return isNew;
        }

        /// <summary>Finds what was lost by now.</summary>
        /// <param name="roundTrip">The usual one.</param>
        /// <param name="isRepeated">Whether some of it was sent again already.</param>
        public bool FindLost(ulong now, ulong roundTrip, bool isRecovering, out bool isRepeated)
        {
            isRepeated = false;
            Deadline = StackState.Never;
            // A little later than usual, as others may have passed it. Without any sign of that, not when much arrived behind it.
            var patience = !_isReordered && (isRecovering || _arrived >= ArrivedOfLoss) ? 0 : Math.Min(_leastRoundTrip / 4, roundTrip);
            var found = false;
            for (var i = 0; i < _segments.Count; i++)
            {
                var segment = _segments[i];
                if (segment.State != SentState.Travelling || segment.SentAt > _latestSentAt || (segment.SentAt == _latestSentAt && segment.To >= _latestTo))
                    continue;
                var lostAt = segment.SentAt + _latestRoundTrip + patience;
                if (lostAt > now)
                {
                    // All that are waited for together.
                    Deadline = Deadline == StackState.Never || lostAt > Deadline ? lostAt : Deadline;
                    continue;
                }

                found = true;
                isRepeated |= segment.IsRepeated;
                Lose(i);
            }

            return found;
        }

        public void LoseFirst()
        {
            if (_segments.Count != 0 && _segments[0].State == SentState.Travelling)
                Lose(0);
        }

        /// <summary>Everything, also what had arrived: the other side may have thrown it away (RFC 2018 §8).</summary>
        public void LoseAll()
        {
            for (var i = 0; i < _segments.Count; i++)
            {
                var segment = _segments[i];
                segment.State = SentState.Lost;
                _segments[i] = segment;
            }

            _lost = _segments.Count;
            _arrived = 0;
            Travelling = 0;
            Deadline = StackState.Never;
        }

        public void Clear()
        {
            _segments.Clear();
            _arrived = _lost = 0;
            Travelling = 0;
            Deadline = StackState.Never;
        }

        private void Lose(int index)
        {
            var segment = _segments[index];
            segment.State = SentState.Lost;
            _segments[index] = segment;
            Travelling -= segment.Length;
            _lost++;
        }

        // Takes it out of what is counted for its state.
        private void Drop(in SentSegment segment)
        {
            if (segment.State == SentState.Travelling)
                Travelling -= segment.Length;
            else if (segment.State == SentState.Lost)
                _lost--;
            else
                _arrived--;
        }

        private void Deliver(in SentSegment segment, ulong now, bool isAmbiguous)
        {
            if (segment.To > _farthest)
                _farthest = segment.To;
            else if (!segment.IsRepeated)
                _isReordered = true;
            var roundTrip = now - segment.SentAt;
            if (segment.IsRepeated && (isAmbiguous || roundTrip < _leastRoundTrip))
                return;
            if (!segment.IsRepeated && (roundTrip <= _leastRoundTrip || now - _leastRoundTripAt > LeastRoundTripLife))
            {
                _leastRoundTrip = roundTrip;
                _leastRoundTripAt = now;
            }

            _latestRoundTrip = roundTrip;
            if (segment.SentAt < _latestSentAt || (segment.SentAt == _latestSentAt && segment.To <= _latestTo))
                return;
            _latestSentAt = segment.SentAt;
            _latestTo = segment.To;
        }
    }
}
