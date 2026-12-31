using System;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    /// <summary>
    /// The states that MWAIT can be asked for (#102; Intel SDM Vol. 2, CPUID leaf 5, and Vol. 3A, "MONITOR/MWAIT"). Without hardware, and so tested on the
    /// host. C1 is not among them: HLT is that.
    /// </summary>
    internal static class MwaitStates
    {
        private const uint HasStates = 1 << 0;          // ECX: the rest of the leaf counts
        private const int FirstDeep = 2;
        private const int Last = 7;
        private const int BitsPerState = 4;
        private const uint StateMask = 0xF;
        private const long Microsecond = 1000;

        // CPUID says which states there are and not how long they take, which only the firmware's ACPI code or a table for each model would. These are on
        // the long side for all of them.
        private static long Worthwhile(int state) => state switch
        {
            2 => 200 * Microsecond,
            3 => 600 * Microsecond,
            4 => 1_000 * Microsecond,
            5 => 2_000 * Microsecond,
            6 => 5_000 * Microsecond,
            _ => 10_000 * Microsecond,
        };

        public static int Read(CpuidResult leaf, Span<IdleState> states)
        {
            var count = 0;
            for (var state = FirstDeep; state <= Last && count < states.Length && (leaf.Ecx & HasStates) != 0; state++)
            {
                // EDX counts each state's variants. The hint has the state less one, and then the variant, of which the first is asked for.
                if ((leaf.Edx >> (state * BitsPerState) & StateMask) != 0)
                    states[count++] = new IdleState((uint)(state - 1) << BitsPerState, Worthwhile(state));
            }

            return count;
        }
    }
}
