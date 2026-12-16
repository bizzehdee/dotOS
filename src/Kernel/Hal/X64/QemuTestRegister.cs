namespace DotKernel.Hal
{
    // A device register with a known value on QEMU's q35 machine, for the cache-modes test scenario only:
    // the HPET's general capabilities register, whose bits 31:16 hold the vendor ID, 0x8086 under QEMU.
    // The address is QEMU's fixed one; real platforms find the HPET through ACPI (M4).
    internal static unsafe class QemuTestRegister
    {
        public const ulong Page = 0xFED0_0000;
        public const ulong Offset = 0;
        public const string Name = "HPET capabilities";

        public static ulong Read(ulong address) => *(uint*)address;

        public static bool Matches(ulong value) => (value >> 16) == 0x8086;
    }
}
