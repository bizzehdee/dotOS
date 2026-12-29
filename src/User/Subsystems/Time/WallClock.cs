namespace DotKernel.TimeSubsystem
{
    /// <summary>
    /// Wall-clock UTC (#56) as an offset from monotonic time: set once from a reading and the monotonic time it was taken
    /// at, it then follows the monotonic clock, so it never jumps unless set again. Not thread-safe: the service locks.
    /// </summary>
    internal sealed class WallClock
    {
        /// <summary>How far the network may be from the machine's own clock (#89): its answers can be forged, and an old date makes expired certificates good.</summary>
        public const ulong MostFromClock = 24UL * 3600 * 1_000_000_000;

        private ulong _offset;
        private ulong _clockOffset;                         // by the last reading of a clock

        public bool IsSet { get; private set; }

        /// <summary>Whether a clock set it (#142), rather than only a seed or the network.</summary>
        public bool FromClock { get; private set; }

        /// <summary>Whether what it shows is from the network.</summary>
        public bool FromNetwork { get; private set; }

        /// <summary>
        /// UTC was <paramref name="unixNanoseconds"/> at monotonic <paramref name="monotonic"/>, from a clock. What the network said stays when it is
        /// close enough.
        /// </summary>
        public bool TrySet(ulong unixNanoseconds, ulong monotonic)
        {
            if (unixNanoseconds < monotonic)
                return false;               // before the machine booted, as far as this clock can tell
            _clockOffset = unixNanoseconds - monotonic;
            FromClock = true;
            IsSet = true;
            if (FromNetwork && IsNearClock(_offset))
                return true;
            _offset = _clockOffset;
            FromNetwork = false;
            return true;
        }

        /// <summary>The same from a time server; false, and nothing changes, when it is too far from what a clock said.</summary>
        public bool TrySetFromNetwork(ulong unixNanoseconds, ulong monotonic)
        {
            // From what the clock said, not from what is shown: else many small steps would lead anywhere.
            if (unixNanoseconds < monotonic || (FromClock && !IsNearClock(unixNanoseconds - monotonic)))
                return false;
            _offset = unixNanoseconds - monotonic;
            IsSet = true;
            FromNetwork = true;
            return true;
        }

        /// <summary>
        /// As <see cref="TrySet"/>, from a weak source (#142): ignored once a clock or the network has set it, so a firmware's fake
        /// date never replaces a better one. <paramref name="applied"/> says whether it was taken.
        /// </summary>
        public bool TrySeed(ulong unixNanoseconds, ulong monotonic, out bool applied)
        {
            applied = false;
            if (unixNanoseconds < monotonic)
                return false;
            if (FromClock || FromNetwork)
                return true;
            _offset = unixNanoseconds - monotonic;
            IsSet = true;
            applied = true;
            return true;
        }

        public bool TryRead(ulong monotonic, out ulong unixNanoseconds)
        {
            unixNanoseconds = IsSet ? _offset + monotonic : 0;
            return IsSet;
        }

        private bool IsNearClock(ulong offset) => (offset > _clockOffset ? offset - _clockOffset : _clockOffset - offset) <= MostFromClock;
    }
}
