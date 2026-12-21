using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.TimeSubsystem
{
    /// <summary><see cref="ITime"/> (#56): the kernel clock, and a <see cref="WallClock"/> only sources may set.</summary>
    internal sealed class TimeService : ITime
    {
        private static Lock s_lock;

        private readonly WallClock _clock = new WallClock();

        public Status Monotonic(out ulong nanoseconds)
        {
            nanoseconds = Clock.MonotonicNanoseconds;
            return Status.Ok;
        }

        public Status UtcNow(out ulong unixNanoseconds)
        {
            var now = Clock.MonotonicNanoseconds;
            s_lock.Enter();
            var set = _clock.TryRead(now, out unixNanoseconds);
            s_lock.Exit();
            return set ? Status.Ok : Status.WouldBlock;
        }

        public Status SetUtc(ulong unixNanoseconds)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Source))
                return Status.MissingRights;
            var now = Clock.MonotonicNanoseconds;
            s_lock.Enter();
            var set = _clock.TrySet(unixNanoseconds, now);
            s_lock.Exit();
            return set ? Status.Ok : Status.InvalidArgument;
        }
    }
}
