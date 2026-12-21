using System.Threading;

namespace DotKernel.Core.Debug
{
    /// <summary>
    /// The last <see cref="Size"/> bytes the kernel log wrote (#60), numbered by a running count from boot, for the Log
    /// subsystem to read (<c>KernelLogRead</c>). Appending never blocks and never fails: an old byte is simply overwritten. A
    /// read that races an append may see a byte of the newer text, which a log reader tolerates. Pure: tested on the host.
    /// </summary>
    internal static unsafe class LogRing
    {
        public const int Size = 64 * 1024;

        private static Storage s_storage;
        private static long s_total;

        /// <summary>How many bytes the log has written since boot.</summary>
        public static long Total => Interlocked.Add(ref s_total, 0);

        public static void Append(byte value)
        {
            var at = Interlocked.Add(ref s_total, 1) - 1;
            fixed (Storage* storage = &s_storage)
                storage->Bytes[at % Size] = value;
        }

        /// <summary>
        /// Copies at most <paramref name="length"/> bytes from position <paramref name="from"/> to <paramref name="destination"/>,
        /// starting later when <paramref name="from"/> has already been overwritten. <paramref name="start"/> says where the copy
        /// began, and the return value is where it ended: the position to read from next.
        /// </summary>
        public static long Copy(long from, byte* destination, int length, out long start)
        {
            fixed (Storage* storage = &s_storage)
                return Copy(storage->Bytes, Size, Total, from, destination, length, out start);
        }

        /// <summary>The copy over any ring, for the host tests.</summary>
        public static long Copy(byte* ring, int size, long total, long from, byte* destination, int length, out long start)
        {
            start = from < 0 ? 0 : from;
            if (start < total - size)
                start = total - size;
            if (start > total)
                start = total;
            var count = total - start < length ? total - start : length;
            for (long i = 0; i < count; i++)
                destination[i] = ring[(start + i) % size];
            return start + count;
        }

        private struct Storage
        {
            public fixed byte Bytes[Size];
        }
    }
}
