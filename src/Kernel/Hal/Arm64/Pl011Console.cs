namespace DotKernel.Hal.Arm64
{
    // Polled PL011 UART at QEMU virt's fixed address, 0x0900_0000. Hal/Arm64/Entry.S maps that page
    // at the same virtual address. The firmware has already set the line up. Transmit is polled;
    // receive can raise the UART's interrupt (PL011 TRM, DDI 0183G).
    internal static class Pl011Console
    {
        public const nuint Pl011Base = 0x0900_0000;
        private const nuint DataRegister = Pl011Base + 0x000;
        private const nuint FlagRegister = Pl011Base + 0x018;
        private const uint FlagTransmitFifoFull = 1 << 5;
        private const uint FlagReceiveFifoEmpty = 1 << 4;
        private const nuint InterruptMask = Pl011Base + 0x038;
        private const nuint InterruptClear = Pl011Base + 0x044;
        // A 1 in IMSC enables. Receive alone stays silent for a burst below the FIFO's trigger level,
        // so the receive timeout is enabled too.
        private const uint InterruptReceive = 1 << 4;
        private const uint InterruptReceiveTimeout = 1 << 6;

        public static void EnableReceiveInterrupt()
        {
            Instructions.MmioWrite32(InterruptClear, InterruptReceive | InterruptReceiveTimeout);
            Instructions.MmioWrite32(InterruptMask, Instructions.MmioRead32(InterruptMask) | InterruptReceive | InterruptReceiveTimeout);
        }

        // Emptying the FIFO clears both receive interrupts; ICR makes sure.
        public static bool TryRead(out byte value)
        {
            if ((Instructions.MmioRead32(FlagRegister) & FlagReceiveFifoEmpty) != 0)
            {
                Instructions.MmioWrite32(InterruptClear, InterruptReceive | InterruptReceiveTimeout);
                value = 0;
                return false;
            }

            value = (byte)Instructions.MmioRead32(DataRegister);
            return true;
        }

        public static void Write(byte value)
        {
            while ((Instructions.MmioRead32(FlagRegister) & FlagTransmitFifoFull) != 0)
            {
            }

            Instructions.MmioWrite32(DataRegister, value);
        }
    }
}
