using DotKernel.Interfaces;

namespace DotKernel.InputSubsystem
{
    /// <summary>
    /// Typematic repeat (#56): the last key held down that gives a character repeats after <see cref="DelayNanoseconds"/>,
    /// then every <see cref="IntervalNanoseconds"/>, until it comes up or another key goes down. Times are monotonic
    /// nanoseconds. Not thread-safe: the Input service holds its lock.
    /// </summary>
    internal sealed class RepeatSchedule
    {
        public const ulong DelayNanoseconds = 500_000_000;
        public const ulong IntervalNanoseconds = 33_000_000;

        private KeyCode _key;
        private ulong _due;

        public KeyCode Key => _key;

        /// <summary>When the next repeat is due, or 0 when nothing repeats.</summary>
        public ulong Due => _key == KeyCode.None ? 0 : _due;

        /// <summary>A key went down: it repeats if it gives a character, and nothing else does any more.</summary>
        public void Down(KeyCode code, bool givesCharacter, ulong now)
        {
            _key = givesCharacter ? code : KeyCode.None;
            _due = now + DelayNanoseconds;
        }

        public void Up(KeyCode code)
        {
            if (code == _key)
                _key = KeyCode.None;
        }

        /// <summary>Whether a repeat is due at <paramref name="now"/>; if so it is taken and the next one scheduled.</summary>
        public bool TryTake(ulong now, out KeyCode code)
        {
            code = _key;
            if (_key == KeyCode.None || now < _due)
                return false;
            _due += IntervalNanoseconds;
            if (_due <= now)
                _due = now + IntervalNanoseconds;      // fell behind: no burst of catch-up repeats
            return true;
        }
    }
}
