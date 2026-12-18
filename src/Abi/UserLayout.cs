namespace DotKernel.Abi
{
    /// <summary>
    /// How the kernel divides a user half of 2^N bytes (#32, #42): it loads the image in [4 MiB, 2^(N-3)) and puts the
    /// initial stack's top in [2^(N-1), 2^N - 16 MiB), with the stack, its guard page and the TLS block hanging below
    /// that top. The window between, [2^(N-3), 2^(N-1) - 16 MiB), belongs to the user runtime, which maps its heap and
    /// thread stacks there; the kernel never places anything in it. The 16 MiB below 2^(N-1) stay free for an initial
    /// stack whose top is 2^(N-1) itself. N is <c>StartInfo.AddressBits</c>. Shared by the kernel and user images.
    /// </summary>
    internal static class UserLayout
    {
        public const ulong StackReserve = 16UL * 1024 * 1024;

        /// <summary>The lowest address of the user runtime's window: the end of the image range.</summary>
        public static ulong RuntimeWindowLow(int addressBits) => 1UL << (addressBits - 3);

        /// <summary>One past the highest address of the user runtime's window, <see cref="StackReserve"/> below the stack range.</summary>
        public static ulong RuntimeWindowHigh(int addressBits) => (1UL << (addressBits - 1)) - StackReserve;
    }
}
