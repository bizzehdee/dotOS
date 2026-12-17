namespace DotKernel.Hal.RiscV64
{
    // An NS16550A UART's receive side (PC16550D datasheet), for the serial-receive scenario: the console
    // itself goes through the SBI debug console. Registers are 1 << reg-shift bytes apart.
    internal static class Ns16550
    {
        private const uint RegisterData = 0;
        private const uint RegisterInterruptEnable = 1;
        private const uint RegisterLineStatus = 5;
        private const byte InterruptEnableReceivedData = 0x01;     // ERBFI
        private const byte LineStatusDataReady = 0x01;

        private static ulong s_mmio;
        private static int s_shift;

        public static void EnableReceiveInterrupt(ulong mmio, int shift)
        {
            s_mmio = mmio;
            s_shift = shift;
            Instructions.MmioWrite8(Register(RegisterInterruptEnable), InterruptEnableReceivedData);
        }

        // Reading the data register clears the received-data interrupt once the FIFO is below its trigger.
        public static bool TryRead(out byte value)
        {
            var ready = s_mmio != 0 && (Instructions.MmioRead8(Register(RegisterLineStatus)) & LineStatusDataReady) != 0;
            value = ready ? Instructions.MmioRead8(Register(RegisterData)) : (byte)0;
            return ready;
        }

        private static ulong Register(uint index) => s_mmio + ((ulong)index << s_shift);
    }
}
