namespace DotKernel.TimeSubsystem
{
    /// <summary>
    /// Wall-clock UTC (#56) as an offset from monotonic time: set once from a reading and the monotonic time it was taken
    /// at, it then follows the monotonic clock, so it never jumps unless set again. Not thread-safe: the service locks.
    /// </summary>
    internal sealed class WallClock
    {
        private ulong _offset;

        public bool IsSet { get; private set; }

        /// <summary>Whether a clock set it (#142), rather than only a seed.</summary>
        public bool FromClock { get; private set; }

        /// <summary>UTC was <paramref name="unixNanoseconds"/> at monotonic <paramref name="monotonic"/>, from a clock.</summary>
        public bool TrySet(ulong unixNanoseconds, ulong monotonic)
        {
            if (unixNanoseconds < monotonic)
                return false;               // before the machine booted, as far as this clock can tell
            _offset = unixNanoseconds - monotonic;
            IsSet = true;
            FromClock = true;
            return true;
        }

        /// <summary>
        /// As <see cref="TrySet"/>, from a weak source (#142): ignored once a clock has set it, so a firmware's fake date
        /// never replaces a real clock's reading. <paramref name="applied"/> says whether it was taken.
        /// </summary>
        public bool TrySeed(ulong unixNanoseconds, ulong monotonic, out bool applied)
        {
            applied = false;
            if (unixNanoseconds < monotonic)
                return false;
            if (FromClock)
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
    }
}
