#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.FileSystemSubsystem
{
    /// <summary>The time for what is changed (#75): Time's, asked for now and then and not at every change.</summary>
    internal sealed class FileClock
    {
        private const ulong AskAgainNanoseconds = 1_000_000_000;

        private readonly TimeProxy _time;
        private Lock _lock = new Lock();
        private ulong _askedAt;
        private ulong _start;                   // what the monotonic clock's 0 is in UTC; 0 when unknown

        public FileClock(TimeProxy time) => _time = time;

        /// <summary>Nanoseconds since 1970 in UTC, or 0 while nobody knows.</summary>
        public ulong Now()
        {
            var now = Clock.MonotonicNanoseconds;
            _lock.Enter();
            var isOld = _askedAt == 0 || now - _askedAt >= AskAgainNanoseconds;
            if (isOld)
                _askedAt = now;
            var start = _start;
            _lock.Exit();
            // Only the one that found it old asks, which can take long while Time is restarted.
            if (isOld && _time.UtcNow(out var utc) == Status.Ok)
            {
                start = utc > now ? utc - now : 0;
                _lock.Enter();
                _start = start;
                _lock.Exit();
            }

            return start == 0 ? 0 : start + now;
        }
    }
}
