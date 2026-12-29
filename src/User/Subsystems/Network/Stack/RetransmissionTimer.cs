#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>How long to wait for an acknowledgment (RFC 6298), from how long they took.</summary>
    internal sealed class RetransmissionTimer
    {
        public const ulong First = StackState.Second;

        private const ulong Least = StackState.Second;
        private const ulong Most = 60 * StackState.Second;

        private ulong _variation;

        /// <summary>The smoothed time to the other side and back; 0 while it is not known.</summary>
        public ulong RoundTrip { get; private set; }

        public ulong Wait { get; private set; } = First;

        public void Measured(ulong time)
        {
            if (RoundTrip == 0)
            {
                RoundTrip = time == 0 ? 1 : time;
                _variation = time / 2;
            }
            else
            {
                var difference = time > RoundTrip ? time - RoundTrip : RoundTrip - time;
                _variation = ((3 * _variation) + difference) / 4;
                RoundTrip = ((7 * RoundTrip) + time) / 8;
                if (RoundTrip == 0)
                    RoundTrip = 1;
            }

            Wait = Limit(RoundTrip + (4 * _variation));
        }

        /// <summary>It was too short, or the network is overloaded: twice as long until there is a new measurement.</summary>
        public void BackOff() => Wait = Limit(2 * Wait);

        private static ulong Limit(ulong wait) => wait < Least ? Least : Math.Min(wait, Most);
    }
}
