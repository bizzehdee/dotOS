namespace DotKernel.Hal
{
    // A device register with a known value on QEMU's virt machine, for the cache-modes test scenario only:
    // the PL011's UARTPeriphID0, which is 0x11 (PL011 TRM, "Peripheral identification registers").
    internal static unsafe class QemuTestRegister
    {
        public const ulong Page = 0x0900_0000;
        public const ulong Offset = 0xFE0;
        public const string Name = "PL011 PeriphID0";

        public static ulong Read(ulong address) => *(uint*)address;

        public static bool Matches(ulong value) => (value & 0xFF) == 0x11;
    }
}
