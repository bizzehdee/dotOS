namespace DotKernel.Hal.Arm64
{
    // Polled PL011 UART at QEMU virt's fixed address, 0x0900_0000. Hal/Arm64/Entry.S maps that page
    // at the same virtual address. The firmware has already set the line up; this only transmits.
    internal static class Pl011Console
    {
        private const nuint Pl011Base = 0x0900_0000;
        private const nuint DataRegister = Pl011Base + 0x000;
        private const nuint FlagRegister = Pl011Base + 0x018;
        private const uint FlagTransmitFifoFull = 1 << 5;

        public static void Write(byte value)
        {
            while ((Instructions.MmioRead32(FlagRegister) & FlagTransmitFifoFull) != 0)
            {
            }

            Instructions.MmioWrite32(DataRegister, value);
        }
    }
}
