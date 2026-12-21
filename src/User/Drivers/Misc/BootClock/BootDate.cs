#nullable enable
namespace DotKernel.Drivers.BootClock
{
    /// <summary>
    /// The kernel's description of the date at boot (#55): 16 bytes little-endian, magic <c>DKBT1</c>, then the UNIX time in
    /// seconds that Limine read from the firmware's clock, which, as with the CMOS clock, is taken to hold UTC.
    /// </summary>
    internal static class BootDate
    {
        public const int DescriptionBytes = 16;
        private const ulong Magic = 0x0000_0031_5442_4B44;     // "DKBT1"

        /// <summary>UTC now: the boot date plus <paramref name="sinceBootNanoseconds"/>; false for a description that is not one.</summary>
        public static bool TryUtcNow(byte[]? description, ulong sinceBootNanoseconds, out ulong unixNanoseconds)
        {
            unixNanoseconds = 0;
            if (description == null || description.Length < DescriptionBytes || U64(description, 0) != Magic)
                return false;
            var seconds = U64(description, 8);
            if (seconds == 0 || seconds > long.MaxValue / 1_000_000_000L)
                return false;
            unixNanoseconds = seconds * 1_000_000_000UL + sinceBootNanoseconds;
            return true;
        }

        private static ulong U64(byte[] bytes, int at)
        {
            ulong value = 0;
            for (var i = 7; i >= 0; i--)
                value = value << 8 | bytes[at + i];
            return value;
        }
    }
}
