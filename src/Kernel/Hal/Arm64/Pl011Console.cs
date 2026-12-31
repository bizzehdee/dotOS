namespace DotKernel.Hal.Arm64
{
    // Polled PL011 UART at QEMU virt's fixed address, 0x0900_0000, or where a Raspberry Pi's device tree says (#128). Hal/Arm64/Entry.S maps the
    // former at the same virtual address through TTBR0, which user address spaces take over (#29), and the Raspberry Pi's boot shim the latter in the
    // direct map, so once the kernel's tables are active the console moves to a mapping in the kernel's device window (Remap).
    // The firmware has already set the line up. Transmit is polled; receive can raise the UART's
    // interrupt (PL011 TRM, DDI 0183G).
    internal static class Pl011Console
    {
        private const nuint VirtBase = 0x0900_0000;
        private const nuint DataOffset = 0x000;
        private const nuint FlagOffset = 0x018;
        private const uint FlagTransmitFifoFull = 1 << 5;
        private const uint FlagReceiveFifoEmpty = 1 << 4;
        private const nuint InterruptMaskOffset = 0x038;
        private const nuint InterruptClearOffset = 0x044;

        // Where the registers are reached: the identity mapping, then the device window.
        private static nuint s_base = VirtBase;

        private static nuint DataRegister => s_base + DataOffset;

        private static nuint FlagRegister => s_base + FlagOffset;

        private static nuint InterruptMask => s_base + InterruptMaskOffset;

        private static nuint InterruptClear => s_base + InterruptClearOffset;

        /// <summary>Its registers' physical address, or 0 on a machine that has none.</summary>
        public static nuint Physical { get; private set; } = VirtBase;

        /// <summary>It is elsewhere on this machine, and reached at <paramref name="mapped"/>; both are 0 when there is none.</summary>
        public static void Move(nuint physical, nuint mapped)
        {
            Physical = physical;
            s_base = mapped;
        }

        /// <summary>Reaches the UART at <paramref name="mapped"/> from now on.</summary>
        public static void Remap(nuint mapped) => s_base = mapped;
        // A 1 in IMSC enables. Receive alone stays silent for a burst below the FIFO's trigger level,
        // so the receive timeout is enabled too.
        private const uint InterruptReceive = 1 << 4;
        private const uint InterruptReceiveTimeout = 1 << 6;

        public static void EnableReceiveInterrupt()
        {
            Instructions.MmioWrite32(InterruptClear, InterruptReceive | InterruptReceiveTimeout);
            Instructions.MmioWrite32(InterruptMask, Instructions.MmioRead32(InterruptMask) | InterruptReceive | InterruptReceiveTimeout);
        }

        // Emptying the FIFO clears both receive interrupts. Clearing them here through ICR too would lose the interrupt of a
        // byte that arrives in between, and QEMU raises no other while that byte waits (#151).
        public static bool TryRead(out byte value)
        {
            if ((Instructions.MmioRead32(FlagRegister) & FlagReceiveFifoEmpty) != 0)
            {
                value = 0;
                return false;
            }

            value = (byte)Instructions.MmioRead32(DataRegister);
            return true;
        }

        public static void Write(byte value)
        {
            if (s_base == 0)
                return;
            while ((Instructions.MmioRead32(FlagRegister) & FlagTransmitFifoFull) != 0)
            {
            }

            Instructions.MmioWrite32(DataRegister, value);
        }
    }
}
