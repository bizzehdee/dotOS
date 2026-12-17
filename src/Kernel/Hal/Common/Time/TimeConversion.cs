namespace DotKernel.Hal.Time
{
    // Converts between counter counts and nanoseconds without overflowing 64 bits. Exact for any count
    // as long as the frequency is below 2^34 Hz (about 17 GHz), which every clock and timer here is: the
    // remainder part multiplies a value below 10^9 (or below the frequency) by the other operand.
    internal static class TimeConversion
    {
        public const ulong NanosecondsPerSecond = 1_000_000_000;

        /// <summary>Nanoseconds that <paramref name="counts"/> of a <paramref name="frequency"/> Hz counter take, rounded down.</summary>
        public static ulong ToNanoseconds(ulong counts, ulong frequency) =>
            counts / frequency * NanosecondsPerSecond + counts % frequency * NanosecondsPerSecond / frequency;

        /// <summary>Counts of a <paramref name="frequency"/> Hz counter in <paramref name="nanoseconds"/>, rounded up.</summary>
        public static ulong ToCounts(ulong nanoseconds, ulong frequency) =>
            nanoseconds / NanosecondsPerSecond * frequency
            + (nanoseconds % NanosecondsPerSecond * frequency + NanosecondsPerSecond - 1) / NanosecondsPerSecond;
    }
}
