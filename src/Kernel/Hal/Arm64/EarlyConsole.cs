namespace DotKernel.Hal
{
    // Polled PL011 UART at QEMU virt's fixed address, 0x0900_0000. Hal/Arm64/Entry.S maps that page
    // at the same virtual address. The firmware has already set the line up; this only transmits.
    internal static class EarlyConsole
    {
        private const nuint Pl011Base = 0x0900_0000;
        private const nuint DataRegister = Pl011Base + 0x000;
        private const nuint FlagRegister = Pl011Base + 0x018;
        private const uint FlagTransmitFifoFull = 1 << 5;

        public static void Initialise()
        {
        }

        public static void WriteLine(string text)
        {
            Write(text);
            WriteByte((byte)'\r');
            WriteByte((byte)'\n');
        }

        public static void Write(string text)
        {
            for (var i = 0; i < text.Length; i++)
                WriteByte(text[i] < 0x80 ? (byte)text[i] : (byte)'?');
        }

        private static void WriteByte(byte value)
        {
            while ((Cpu.MmioRead32(FlagRegister) & FlagTransmitFifoFull) != 0)
            {
            }

            Cpu.MmioWrite32(DataRegister, value);
        }
    }
}
