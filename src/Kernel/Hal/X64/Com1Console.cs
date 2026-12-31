namespace DotKernel.Hal.X64
{
    // Polled 16550 UART on COM1 (I/O port 0x3F8 on QEMU's q35), 115200 baud, 8N1 (PC16550D datasheet).
    // Used until the real console driver exists (M9). Transmit is polled; receive can raise ISA IRQ 4.
    internal static class Com1Console
    {
        private const ushort Com1 = 0x3F8;
        private const ushort Data = Com1 + 0;            // with DLAB set: divisor low byte
        private const ushort InterruptEnable = Com1 + 1; // with DLAB set: divisor high byte
        private const ushort FifoControl = Com1 + 2;
        private const ushort LineControl = Com1 + 3;
        private const ushort ModemControl = Com1 + 4;
        private const ushort LineStatus = Com1 + 5;

        private const byte LineControlDivisorLatch = 0x80;
        private const byte LineControl8N1 = 0x03;
        private const byte FifoEnableAndClear = 0x07;
        private const byte ModemControlDtrRts = 0x03;
        private const byte LineStatusTransmitterEmpty = 0x20;
        private const byte LineStatusDataReady = 0x01;
        private const byte InterruptEnableReceivedData = 0x01;     // ERBFI
        private const byte ModemControlOut2 = 0x08;                // gates the UART's IRQ line on PCs

        public const int IsaIrq = 4;
        // 115200 baud: the UART clock divided by 16, divided by 1.
        private const byte BaudDivisor = 1;

        public static void Initialise()
        {
            Instructions.OutByte(InterruptEnable, 0);
            Instructions.OutByte(LineControl, LineControlDivisorLatch);
            Instructions.OutByte(Data, BaudDivisor);
            Instructions.OutByte(InterruptEnable, 0);
            Instructions.OutByte(LineControl, LineControl8N1);
            Instructions.OutByte(FifoControl, FifoEnableAndClear);
            Instructions.OutByte(ModemControl, ModemControlDtrRts);
        }

        public static void EnableReceiveInterrupt()
        {
            Instructions.OutByte(ModemControl, ModemControlDtrRts | ModemControlOut2);
            Instructions.OutByte(InterruptEnable, InterruptEnableReceivedData);
        }

        private static byte s_interrupts;
        private static byte s_modem;

        /// <summary>Before a sleep (#109).</summary>
        public static void Save()
        {
            s_interrupts = Instructions.InByte(InterruptEnable);
            s_modem = Instructions.InByte(ModemControl);
        }

        public static void Restore()
        {
            Initialise();
            Instructions.OutByte(ModemControl, s_modem);
            Instructions.OutByte(InterruptEnable, s_interrupts);
        }

        // Reading the data register clears the received-data interrupt once the FIFO is below its trigger.
        public static bool TryRead(out byte value)
        {
            var ready = (Instructions.InByte(LineStatus) & LineStatusDataReady) != 0;
            value = ready ? Instructions.InByte(Data) : (byte)0;
            return ready;
        }

        public static void Write(byte value)
        {
            while ((Instructions.InByte(LineStatus) & LineStatusTransmitterEmpty) == 0)
            {
            }

            Instructions.OutByte(Data, value);
        }
    }
}
