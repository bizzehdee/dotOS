using DotOS.Abi;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    /// <summary>What <see cref="UserCopy"/> needs from an address space: a page walk, and a way to reach a frame.</summary>
    internal unsafe interface IUserPages
    {
        /// <summary>Where user address <paramref name="address"/> leads, and the flags of the page that maps it; false unless memory of a process is there.</summary>
        bool Translate(ulong address, out ulong physical, out PageFlags flags);

        /// <summary>The kernel's pointer to <paramref name="physical"/> (through the direct map).</summary>
        byte* Reach(ulong physical);

        /// <summary>Instructions were written at <paramref name="at"/>, a pointer from <see cref="Reach"/>: they have to get to where CPUs fetch them from.</summary>
        void CodeWritten(byte* at, ulong bytes);
    }

    /// <summary>
    /// Checked copies between the kernel and user memory (#28): the range must lie in the user half, and every page
    /// of it must be a user page with the access needed (Read to copy in, Write to copy out). The kernel never
    /// dereferences the user address: each page is translated through the caller's own tables and reached through
    /// the direct map, so SMAP/PAN stay on and a bad pointer is an error, not a fault. A copy out that fails part way
    /// has written the pages before the bad one. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal static unsafe class UserCopy
    {
        private const ulong PageBytes = UserRange.PageBytes;

        public static Status In<TPages>(ref TPages pages, ulong user, byte* destination, ulong length, ulong limit)
            where TPages : struct, IUserPages
        {
            if (!UserRange.ContainsBytes(user, length, limit))
                return Status.InvalidAddress;
            while (length != 0)
            {
                var chunk = Chunk(user, length);
                if (!pages.Translate(user, out var physical, out var flags) || (flags & (PageFlags.User | PageFlags.Read)) != (PageFlags.User | PageFlags.Read))
                    return Status.InvalidAddress;
                Copy(pages.Reach(physical), destination, chunk);
                user += chunk;
                destination += chunk;
                length -= chunk;
            }

            return Status.Ok;
        }

        public static Status Out<TPages>(ref TPages pages, byte* source, ulong user, ulong length, ulong limit)
            where TPages : struct, IUserPages
        {
            if (!UserRange.ContainsBytes(user, length, limit))
                return Status.InvalidAddress;
            while (length != 0)
            {
                var chunk = Chunk(user, length);
                if (!pages.Translate(user, out var physical, out var flags) || (flags & (PageFlags.User | PageFlags.Write)) != (PageFlags.User | PageFlags.Write))
                    return Status.InvalidAddress;
                Copy(source, pages.Reach(physical), chunk);
                user += chunk;
                source += chunk;
                length -= chunk;
            }

            return Status.Ok;
        }

        /// <summary>
        /// For a debugger (#193): to any readable user page, whatever else it allows, as a breakpoint goes into code.
        /// <paramref name="codeChanged"/> becomes true once an executable page was written, also when a later page is refused.
        /// </summary>
        public static Status Patch<TPages>(ref TPages pages, byte* source, ulong user, ulong length, ulong limit, ref bool codeChanged)
            where TPages : struct, IUserPages
        {
            if (!UserRange.ContainsBytes(user, length, limit))
                return Status.InvalidAddress;
            while (length != 0)
            {
                var chunk = Chunk(user, length);
                if (!pages.Translate(user, out var physical, out var flags) || (flags & (PageFlags.User | PageFlags.Read)) != (PageFlags.User | PageFlags.Read))
                    return Status.InvalidAddress;
                var at = pages.Reach(physical);
                CopyWords(source, at, chunk);
                if ((flags & PageFlags.Execute) != 0)
                {
                    pages.CodeWritten(at, chunk);
                    codeChanged = true;
                }

                user += chunk;
                source += chunk;
                length -= chunk;
            }

            return Status.Ok;
        }

        // The bytes from `user` to the end of its page, or fewer.
        private static ulong Chunk(ulong user, ulong length)
        {
            var left = PageBytes - (user & (PageBytes - 1));
            return length < left ? length : left;
        }

        private static void Copy(byte* from, byte* to, ulong bytes)
        {
            for (ulong i = 0; i < bytes; i++)
                to[i] = from[i];
        }

        // Aligned words in one store each: no CPU may run half of an arm64 or riscv64 instruction.
        private static void CopyWords(byte* from, byte* to, ulong bytes)
        {
            ulong i = 0;
            while (i < bytes)
            {
                if (((ulong)(to + i) & 3) == 0 && bytes - i >= 4)
                {
                    System.Threading.Volatile.Write(ref *(uint*)(to + i), from[i] | (uint)from[i + 1] << 8 | (uint)from[i + 2] << 16 | (uint)from[i + 3] << 24);
                    i += 4;
                }
                else
                {
                    to[i] = from[i];
                    i++;
                }
            }
        }
    }
}
