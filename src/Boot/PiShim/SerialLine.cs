using DotKernel.Hal.DeviceTree;

namespace DotOS.Boot.PiShim
{
    /// <summary>
    /// The PL011 on the header's pins 8 and 10 (GPIO 14 and 15), which is what the kernel writes to: at 115200 baud, 8 bits, no parity. The firmware
    /// gives it to Bluetooth on these boards, and the pins to a lesser UART. BCM2835 ARM Peripherals, chapters 6 and 13.
    /// </summary>
    internal static class SerialLine
    {
        private const ulong Data = 0x00;
        private const ulong Flags = 0x18;
        private const ulong BaudWhole = 0x24;
        private const ulong BaudFraction = 0x28;
        private const ulong LineControl = 0x2C;
        private const ulong Control = 0x30;
        private const uint FlagTransmitFull = 1 << 5;
        private const uint FlagBusy = 1 << 3;
        private const uint EightBitsWithFifos = 0x70;
        private const uint EnabledBothWays = 0x301;
        private const uint BaudRate = 115200;

        private const ulong FunctionSelect1 = 0x04;                 // GPFSEL1: GPIO 10 to 19, three bits each
        private const ulong PullControl = 0x94;                     // GPPUD
        private const ulong PullClock0 = 0x98;                      // GPPUDCLK0
        private const uint FunctionsOf14And15 = 0x3F << 12;
        private const uint BothAlternate0 = (4 << 12) | (4 << 15);
        private const uint PullUp = 2;
        private const uint Pins14And15 = 3 << 14;
        private const ulong PullSettleMicroseconds = 5;             // 150 of the pins' clock cycles
        private const ulong IdleMicroseconds = 20_000;

        private static ulong s_registers;

        /// <summary>Its registers' physical address, or 0 when there is none.</summary>
        public static ulong Registers => s_registers;

        public static void Initialise(FlattenedDeviceTree tree, Mailbox mailbox)
        {
            if (!tree.TryFindRegisters("arm,pl011", 0, out _, out var registers, out _)
                || !tree.TryFindRegisters("brcm,bcm2835-gpio", 0, out _, out var pins, out _))
                return;

            var idle = Machine.Deadline(IdleMicroseconds);
            while ((Machine.Read32(registers + Flags) & FlagBusy) != 0 && !Machine.IsPast(idle))
            {
            }

            Machine.Write32(registers + Control, 0);
            Machine.Write32(pins + FunctionSelect1, (Machine.Read32(pins + FunctionSelect1) & ~FunctionsOf14And15) | BothAlternate0);
            // So that a line with nothing on it is silent.
            Machine.Write32(pins + PullControl, PullUp);
            Machine.Wait(PullSettleMicroseconds);
            Machine.Write32(pins + PullClock0, Pins14And15);
            Machine.Wait(PullSettleMicroseconds);
            Machine.Write32(pins + PullControl, 0);
            Machine.Write32(pins + PullClock0, 0);

            // In 64ths, rounded. Without the clock's rate, the firmware's own settings are left as they are.
            if (mailbox.TryGetSerialClock(out var clock))
            {
                var divisor = (uint)((clock * 4UL + BaudRate / 2) / BaudRate);
                Machine.Write32(registers + BaudWhole, divisor >> 6);
                Machine.Write32(registers + BaudFraction, divisor & 0x3F);
                Machine.Write32(registers + LineControl, EightBitsWithFifos);
            }

            Machine.Write32(registers + Control, EnabledBothWays);
            s_registers = registers;
        }

        public static void Write(string text)
        {
            for (var i = 0; i < text.Length; i++)
                Write((byte)text[i]);
        }

        public static unsafe void Write(byte* text, uint length)
        {
            for (uint i = 0; i < length && text[i] != 0; i++)
                Write(text[i] is >= 0x20 and < 0x7F ? text[i] : (byte)'?');
        }

        public static void WriteHex(ulong value)
        {
            Write("0x");
            for (var shift = 60; shift >= 0; shift -= 4)
            {
                var digit = (uint)(value >> shift) & 0xF;
                Write((byte)(digit < 10 ? '0' + digit : 'a' + digit - 10));
            }
        }

        private static void Write(byte value)
        {
            if (s_registers == 0)
                return;
            while ((Machine.Read32(s_registers + Flags) & FlagTransmitFull) != 0)
            {
            }

            Machine.Write32(s_registers + Data, value);
        }
    }
}
