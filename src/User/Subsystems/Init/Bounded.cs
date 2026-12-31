using System;
using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>Calls to a subsystem that may not answer, for what has to go on all the same: a shutdown (#79) and a suspension (#109).</summary>
    internal static class Bounded
    {
        private const ulong DoneBit = 1;

        public static Status Call(Endpoint endpoint, ulong badge, Func<Endpoint, Status> call)
        {
            var own = endpoint.ForSending(badge, out var status);
            if (status != Status.Ok)
                return status;
            status = call(own);
            own.Close();
            return status;
        }

        /// <summary>On a thread of its own, which stays behind when what it called does not answer; false then.</summary>
        public static bool Within(ulong nanoseconds, Action action)
        {
            var done = Notification.Create(out var status);
            if (status != Status.Ok || Thread.Start(() =>
            {
                action();
                done.Signal(DoneBit);
            }) == null)
                return false;
            return done.Wait(nanoseconds, out _) == Status.Ok;
        }
    }
}
