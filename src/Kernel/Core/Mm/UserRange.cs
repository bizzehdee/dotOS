namespace DotKernel.Core.Mm
{
    /// <summary>
    /// Which addresses user memory may occupy (#29): page-aligned ranges inside <c>[Lowest, limit)</c>, where the
    /// limit is the architecture's top of the user half. The first 64 KiB stay unmapped, so a null pointer plus a
    /// small offset always faults. So does the last page: on x64 the address after it is not canonical, and a CPU that
    /// returns there from a system call faults in the kernel (#239). Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal static class UserRange
    {
        public const ulong PageBytes = 4096;

        /// <summary>The lowest address user memory may start at.</summary>
        public const ulong Lowest = 64 * 1024;

        /// <summary>
        /// Whether <paramref name="pages"/> pages from <paramref name="start"/> may be mapped under
        /// <paramref name="limit"/>, without wrapping: <paramref name="start"/> page-aligned, at least one page.
        /// </summary>
        public static bool ContainsPages(ulong start, ulong pages, ulong limit)
        {
            if (pages == 0 || (start & (PageBytes - 1)) != 0 || start < Lowest || start >= limit)
                return false;
            return pages < (limit - start) / PageBytes;
        }

        /// <summary>
        /// Whether the bytes <c>[start, start + length)</c> lie in the user range under <paramref name="limit"/>,
        /// without wrapping. An empty range is inside when <paramref name="start"/> is.
        /// </summary>
        public static bool ContainsBytes(ulong start, ulong length, ulong limit)
        {
            if (start < Lowest || start >= limit)
                return false;
            return length <= limit - start;
        }
    }
}
