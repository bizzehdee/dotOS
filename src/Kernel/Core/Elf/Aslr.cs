using DotKernel.Abi;

namespace DotKernel.Core.Elf
{
    /// <summary>
    /// Where a user image and its stack go (#32, plan P1 "ASLR for every process"), from random bits and the user half's
    /// size (2^<c>addressBits</c>): the image base page-aligned in [4 MiB, 2^(bits-3) - 1 GiB), so an image of up to
    /// <see cref="ElfImage.MaxSpanBytes"/> fits below 2^(bits-3); the stack top page-aligned in [2^(bits-1),
    /// 2^bits - 16 MiB). The two ranges are disjoint, and the stack's guard page and TLS block below it stay far above
    /// the image's range. Between them lies the user runtime's window (<see cref="UserLayout"/>, #42), where the kernel
    /// places nothing. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal static class Aslr
    {
        public const ulong PageBytes = 4096;
        public const ulong ImageLowest = 4UL * 1024 * 1024;
        public const ulong StackReserve = UserLayout.StackReserve;

        public static ulong ImageBase(ulong random, int addressBits) => ImageLowest + random % ImagePages(addressBits) * PageBytes;

        public static ulong StackTop(ulong random, int addressBits) => (1UL << (addressBits - 1)) + random % StackPages(addressBits) * PageBytes;

        /// <summary>Whole bits of entropy in the image base: log2 of the number of places, rounded down.</summary>
        public static int ImageEntropyBits(int addressBits) => Log2(ImagePages(addressBits));

        public static int StackEntropyBits(int addressBits) => Log2(StackPages(addressBits));

        /// <summary>The user half's address bits for a limit that is a power of two.</summary>
        public static int AddressBits(ulong userLimit) => Log2(userLimit);

        private static ulong ImagePages(int addressBits) => ((1UL << (addressBits - 3)) - ElfImage.MaxSpanBytes - ImageLowest) / PageBytes;

        private static ulong StackPages(int addressBits) => ((1UL << (addressBits - 1)) - StackReserve) / PageBytes;

        private static int Log2(ulong value)
        {
            var bits = -1;
            for (; value != 0; value >>= 1)
                bits++;
            return bits;
        }
    }
}
