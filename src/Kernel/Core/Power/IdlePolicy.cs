using System;
using DotKernel.Hal.Contracts;
using DotOS.Abi;

namespace DotKernel.Core.Power
{
    /// <summary>Which idle state is worth it (#102). Without hardware, and so tested on the host.</summary>
    internal static class IdlePolicy
    {
        /// <summary>The CPU's plain wait for an interrupt.</summary>
        public const int Shallowest = -1;

        /// <summary>
        /// The deepest of <paramref name="states"/>, which go from shallow to deep, that pays off within <paramref name="expected"/> nanoseconds, or
        /// <see cref="Shallowest"/>.
        /// </summary>
        /// <param name="expected">Until this CPU's next timer event; <see cref="long.MaxValue"/> when there is none.</param>
        public static int Choose(ReadOnlySpan<IdleState> states, long expected, PowerProfile profile)
        {
            if (profile == PowerProfile.Performance)
                return Shallowest;
            var chosen = Shallowest;
            for (var i = 0; i < states.Length; i++)
            {
                // To save power it may lose a little time and, when it wakes early, a little power.
                var worthwhile = profile == PowerProfile.Saver ? states[i].WorthwhileNanoseconds / 2 : states[i].WorthwhileNanoseconds;
                if (worthwhile <= expected)
                    chosen = i;
            }

            return chosen;
        }
    }
}
