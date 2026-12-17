namespace DotKernel.Core.Sched
{
    /// <summary>
    /// Nice values to weights (Linux's sched_prio_to_weight, archived): each step is 1.25×, nice 0 is 1024.
    /// Fixed-point weights are scaled by 2^10 more (<see cref="NiceZeroLoad"/>), as Linux does on 64-bit, so a
    /// thread's share of a large group keeps its precision.
    /// </summary>
    internal static class Weights
    {
        public const uint NiceZero = 1024;
        public const int LoadShift = 10;
        public const long NiceZeroLoad = (long)NiceZero << LoadShift;
        public const long MinimumAverage = 2;

        /// <summary>The weight for <paramref name="nice"/>, −20 to 19 (clamped). A switch rather than a table: a
        /// constant array would need corlib support the kernel lacks, or an allocation.</summary>
        public static uint ForNice(int nice) => (nice < -20 ? -20 : nice > 19 ? 19 : nice) switch
        {
            -20 => 88761,
            -19 => 71755,
            -18 => 56483,
            -17 => 46273,
            -16 => 36291,
            -15 => 29154,
            -14 => 23254,
            -13 => 18705,
            -12 => 14949,
            -11 => 11916,
            -10 => 9548,
            -9 => 7620,
            -8 => 6100,
            -7 => 4904,
            -6 => 3906,
            -5 => 3121,
            -4 => 2501,
            -3 => 1991,
            -2 => 1586,
            -1 => 1277,
            0 => 1024,
            1 => 820,
            2 => 655,
            3 => 526,
            4 => 423,
            5 => 335,
            6 => 272,
            7 => 215,
            8 => 172,
            9 => 137,
            10 => 110,
            11 => 87,
            12 => 70,
            13 => 56,
            14 => 45,
            15 => 36,
            16 => 29,
            17 => 23,
            18 => 18,
            _ => 15,
        };

        /// <summary>
        /// A fair entity's fixed-point weight: its group's weight times its own over the group's runnable total.
        /// A thread that is the only runnable one of a nice-0 group gets <see cref="NiceZeroLoad"/>.
        /// </summary>
        public static long Effective(uint groupWeight, uint weight, long groupRunnable)
        {
            if (groupRunnable < weight)
                groupRunnable = weight;
            var effective = ((long)groupWeight << LoadShift) * weight / groupRunnable;
            return effective < MinimumAverage << LoadShift ? MinimumAverage << LoadShift : effective;
        }
    }
}
