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

        public Status SeedUtc(ulong unixNanoseconds)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Source))
                return Status.MissingRights;
            var now = Clock.MonotonicNanoseconds;
            s_lock.Enter();
            var valid = _clock.TrySeed(unixNanoseconds, now, out var applied);
            s_lock.Exit();
            return !valid ? Status.InvalidArgument : applied ? Status.Ok : Status.AlreadyExists;
        }

        /// <summary>For the thread that asks time servers, no caller: <paramref name="unixNanoseconds"/> is what they said it was at <paramref name="monotonic"/>.</summary>
        /// <returns>False when it is too far from the machine's own clock.</returns>
        public bool SetFromNetwork(ulong unixNanoseconds, ulong monotonic)
        {
            s_lock.Enter();
            var isFirst = !_clock.FromNetwork;
            var isTaken = _clock.TrySetFromNetwork(unixNanoseconds, monotonic);
            s_lock.Exit();
            if (!isTaken)
                Debug.Print("a time server is more than a day from this machine's clock; the clock stands");
            else if (isFirst)
                Debug.Print("the time is from the network");
            return isTaken;
        }

        public Status Source(out UtcSource source)
        {
            s_lock.Enter();
            source = !_clock.IsSet ? UtcSource.None : _clock.FromNetwork ? UtcSource.Network : _clock.FromClock ? UtcSource.Clock : UtcSource.Seed;
            s_lock.Exit();
            return Status.Ok;
        }
    }
}
