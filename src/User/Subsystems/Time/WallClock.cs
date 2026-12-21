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

        /// <summary>UTC was <paramref name="unixNanoseconds"/> at monotonic <paramref name="monotonic"/>.</summary>
        public bool TrySet(ulong unixNanoseconds, ulong monotonic)
        {
            if (unixNanoseconds < monotonic)
                return false;               // before the machine booted, as far as this clock can tell
            _offset = unixNanoseconds - monotonic;
            IsSet = true;
            return true;
        }

        public bool TryRead(ulong monotonic, out ulong unixNanoseconds)
        {
            unixNanoseconds = IsSet ? _offset + monotonic : 0;
            return IsSet;
        }
    }
}
