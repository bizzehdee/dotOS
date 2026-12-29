#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>From one place in a stream up to another, which is not in it.</summary>
    internal readonly struct StreamRange
    {
        public StreamRange(long from, long to)
        {
            From = from;
            To = to;
        }

        public long From { get; }

        public long To { get; }
    }

    /// <summary>Which parts of a stream arrived ahead of others: ranges in order that do not touch. The other side makes them, so there is a limit.</summary>
    internal sealed class RangeSet
    {
        private const int Most = 64;

        private readonly List<StreamRange> _ranges = new List<StreamRange>();

        public int Count => _ranges.Count;

        public StreamRange this[int index] => _ranges[index];

        public void Clear() => _ranges.Clear();

        /// <summary>False when there are too many.</summary>
        public bool TryAdd(long from, long to)
        {
            var at = 0;
            while (at < _ranges.Count && _ranges[at].To < from)
                at++;
            var end = at;
            while (end < _ranges.Count && _ranges[end].From <= to)
            {
                from = Math.Min(from, _ranges[end].From);
                to = Math.Max(to, _ranges[end].To);
                end++;
            }

            if (end == at && _ranges.Count == Most)
                return false;
            for (var i = end - 1; i >= at; i--)
                _ranges.RemoveAt(i);
            _ranges.Insert(at, new StreamRange(from, to));
            return true;
        }

        public void RemoveBefore(long until)
        {
            while (_ranges.Count != 0 && _ranges[0].To <= until)
                _ranges.RemoveAt(0);
            if (_ranges.Count != 0 && _ranges[0].From < until)
                _ranges[0] = new StreamRange(until, _ranges[0].To);
        }
    }
}
