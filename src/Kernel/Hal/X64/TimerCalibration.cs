namespace DotKernel.Hal.X64
{
    // The arithmetic of calibrating one counter against another: pure, so host-tested, including the
    // PIT path that QEMU's q35 never reaches (it always has a PM timer).
    internal static class TimerCalibration
    {
        public const ulong FemtosecondsPerSecond = 1_000_000_000_000_000;
        public const ulong PmTimerFrequency = 3_579_545;
        public const ulong PitFrequency = 1_193_182;
        public const ushort PitMaximumCount = 0xFFFF;

        /// <summary>How far a <paramref name="bits"/>-wide up-counter moved from <paramref name="start"/> to <paramref name="end"/>, across at most one wrap.</summary>
        public static ulong Delta(ulong start, ulong end, int bits) =>
            bits >= 64 ? end - start : (end - start) & ((1UL << bits) - 1);

        /// <summary>
        /// The frequency of a counter that moved <paramref name="delta"/> while a reference of
        /// <paramref name="referenceFrequency"/> Hz moved <paramref name="referenceDelta"/>; split so no
        /// product exceeds 64 bits for any delta below 2^64 / referenceFrequency.
        /// </summary>
        public static ulong Frequency(ulong delta, ulong referenceDelta, ulong referenceFrequency) =>
            delta / referenceDelta * referenceFrequency + delta % referenceDelta * referenceFrequency / referenceDelta;

        /// <summary>The HPET's frequency from its tick period in femtoseconds (IA-PC HPET 1.0a, COUNTER_CLK_PERIOD).</summary>
        public static ulong HpetFrequency(uint periodFemtoseconds) => FemtosecondsPerSecond / periodFemtoseconds;

        /// <summary>The PIT count for a window of <paramref name="nanoseconds"/>, rounded up, at most 65535.</summary>
        public static ushort PitCount(ulong nanoseconds)
        {
            var count = (nanoseconds * PitFrequency + 999_999_999) / 1_000_000_000;
            return count > PitMaximumCount ? PitMaximumCount : (ushort)count;
        }
    }
}
