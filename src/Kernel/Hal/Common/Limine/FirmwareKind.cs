namespace DotKernel.Hal.Limine
{
    /// <summary>The firmware types that the kernel starts from, as in the answer to the firmware type request.</summary>
    internal static class FirmwareKind
    {
        /// <summary>LIMINE_FIRMWARE_TYPE_EFI64.</summary>
        public const ulong Efi64 = 2;

        /// <summary>The Raspberry Pi's firmware, with our own boot shim in Limine's place (#128). "DK-PI", so no number of Limine's.</summary>
        public const ulong RaspberryPi = 0x49_502D_4B44;
    }
}
