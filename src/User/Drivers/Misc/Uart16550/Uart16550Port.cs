using DotKernel.Drivers;

namespace DotKernel.Drivers.Uart16550
{
    /// <summary>
    /// A 16550's transmit side (#55) over its registers, each <c>1 &lt;&lt; shift</c> bytes apart. It leaves receive and
    /// interrupts off: Console's input comes from Input.
    /// </summary>
    internal sealed class Uart16550Port
    {
        private const ulong Data = 0;               // THR, or DLL with DLAB set
        private const ulong InterruptEnable = 1;    // IER, or DLM with DLAB set
        private const ulong FifoControl = 2;
        private const ulong LineControl = 3;
        private const ulong ModemControl = 4;
        private const ulong LineStatus = 5;
        private const byte DivisorLatch = 0x80;
        private const byte EightNone1 = 0x03;
        private const byte FifosOnAndCleared = 0x07;
        private const byte DtrAndRts = 0x03;
        private const byte TransmitEmpty = 0x20;

        /// <summary>How many times <see cref="Write"/> reads the line status before writing anyway.</summary>
        public const int MaxPolls = 100000;

        private readonly RegisterBlock _registers;
        private readonly int _shift;

        public Uart16550Port(RegisterBlock registers, int shift)
        {
            _registers = registers;
            _shift = shift;
        }

        /// <summary>
        /// 8N1 with FIFOs and no interrupts; with a nonzero <paramref name="divisor"/> (1 is 115200 baud on the PC's 1.8432
        /// MHz clock) also its rate, which is otherwise left as the firmware set it.
        /// </summary>
        public void Initialise(ushort divisor)
        {
            Write(InterruptEnable, 0);
            if (divisor != 0)
            {
                Write(LineControl, DivisorLatch);
                Write(Data, (byte)divisor);
                Write(InterruptEnable, (byte)(divisor >> 8));
            }

            Write(LineControl, EightNone1);
            Write(FifoControl, FifosOnAndCleared);
            Write(ModemControl, DtrAndRts);
        }

        /// <summary>Sends <paramref name="value"/> once the transmitter has room.</summary>
        public void Write(byte value)
        {
            for (var i = 0; i < MaxPolls && (Read(LineStatus) & TransmitEmpty) == 0; i++)
            {
            }

            Write(Data, value);
        }

        private byte Read(ulong register) => _registers.Read8(register << _shift);

        private void Write(ulong register, byte value) => _registers.Write8(register << _shift, value);
    }
}
