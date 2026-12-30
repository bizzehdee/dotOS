#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.NetworkSubsystem
{
    /// <summary>The pings that callers began (#88), known by the caller's badge.</summary>
    internal sealed class Pings
    {
        public const int MostOfOneApp = 4;

        private readonly StackRunner _runner;
        private readonly CallersRequests<Ping> _requests;

        public Pings(StackRunner runner)
        {
            _runner = runner;
            _requests = new CallersRequests<Ping>(runner.Stack.EndPing);
        }

        /// <param name="done">This one's from now on.</param>
        /// <param name="app">Which app asks, for where it may talk to; null for a caller that may reach everything.</param>
        public Status Begin(ulong high, ulong low, uint milliseconds, Notification done, NetworkApp? app, out ulong ping)
        {
            ping = 0;
            var address = new IpAddress(high, low);
            var status = milliseconds is 0 or > INetwork.MaxPingMilliseconds ? Status.InvalidArgument : Status.Ok;
            if (status == Status.Ok)
            {
                _runner.Enter();
                if (app != null && !app.MayTalkTo(address))
                    status = Status.MissingRights;
                else if (app != null && _requests.CountOfCaller() >= MostOfOneApp)
                    status = Status.QuotaExceeded;
                var begun = status == Status.Ok ? _runner.Stack.BeginPing(address, milliseconds * StackState.Millisecond, _runner.Now, out status) : null;
                if (begun != null)
                    ping = _requests.Add(begun, done);
                _runner.Leave();
            }

            if (status != Status.Ok)
                done.Close();
            return status;
        }

        public Status End(ulong ping, out PingResult result, out ulong nanoseconds)
        {
            result = PingResult.TimedOut;
            nanoseconds = 0;
            _runner.Enter();
            var status = _requests.TryTake(ping, out var ended);
            _runner.Leave();
            if (ended == null)
                return status;
            result = ended.State switch
            {
                PingState.Answered => PingResult.Answered,
                PingState.Failed => PingResult.Unreachable,
                _ => PingResult.TimedOut,
            };
            nanoseconds = ended.Nanoseconds;
            return status;
        }

        /// <summary>With the lock held.</summary>
        public void Sweep(ulong now) => _requests.Sweep(now);
    }
}
