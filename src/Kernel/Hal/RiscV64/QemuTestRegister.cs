namespace DotKernel.Hal
{
    // A device register with a known value on QEMU's virt machine, for the cache-modes test scenario only:
    // the NS16550A's line status register, whose THRE and TEMT bits (0x60) are set while it is not
    // sending. OpenSBI writes the console through this UART, polling until each byte has gone.
    internal static unsafe class QemuTestRegister
    {
        public const ulong Page = 0x1000_0000;
        public const ulong Offset = 5;
        public const string Name = "NS16550A LSR";

        public static ulong Read(ulong address) => *(byte*)address;

        public static bool Matches(ulong value) => (value & 0x60) == 0x60;
    }
}
