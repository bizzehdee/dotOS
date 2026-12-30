using System;
using System.Runtime.Intrinsics;

namespace DotOS.User.Runtime
{
    /// <summary>
    /// Copies pixels between ordinary or write-combining memory (#100), 16 bytes at a time where the machine can. <see cref="Span{T}.CopyTo"/> has to do for any memory, and so
    /// takes twice to four times as long when both lie differently within a word, as windows mostly do.
    /// </summary>
    internal static unsafe class Pixels
    {
        /// <param name="to">Has room for all of them.</param>
        public static void Copy(ReadOnlySpan<uint> from, uint* to) => Copy(from, new Span<uint>(to, from.Length));

        /// <param name="from">Has as many as <paramref name="to"/>.</param>
        public static void Copy(uint* from, Span<uint> to) => Copy(new ReadOnlySpan<uint>(from, to.Length), to);

        private static void Copy(ReadOnlySpan<uint> from, Span<uint> to)
        {
            var done = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                for (; done <= to.Length - Vector128<uint>.Count; done += Vector128<uint>.Count)
                    Vector128.Create(from.Slice(done, Vector128<uint>.Count)).CopyTo(to.Slice(done, Vector128<uint>.Count));
            }

            from.Slice(done).CopyTo(to.Slice(done));
        }
    }
}
