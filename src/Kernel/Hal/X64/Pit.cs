namespace DotKernel.Hal.X64
{
    // The 8254 PIT's channel 2, polled through port 0x61 (ICH9 datasheet, "8254 Timers" and NMI_SC):
    // the last-resort reference for calibration. Mode 0 raises OUT at terminal count.
    internal static class Pit
    {
        private const ushort Channel2 = 0x42;
        private const ushort Command = 0x43;
        private const ushort Control = 0x61;
        private const byte Channel2Mode0Binary = 0xB0;     // counter 2, LSB then MSB, mode 0, binary
        private const byte ControlGate = 1 << 0;
        private const byte ControlSpeaker = 1 << 1;
        private const byte ControlOut = 1 << 5;
        private const byte ControlWritable = 0x0F;         // bits 7:4 are status and must be written as 0

        /// <summary>Loads <paramref name="count"/> with the gate low, so counting starts only at <see cref="Go"/>.</summary>
        public static void Load(ushort count)
        {
            var control = (byte)(Instructions.InByte(Control) & ControlWritable & ~(ControlGate | ControlSpeaker));
            Instructions.OutByte(Control, control);
            Instructions.OutByte(Command, Channel2Mode0Binary);
            Instructions.OutByte(Channel2, (byte)count);
            Instructions.OutByte(Channel2, (byte)(count >> 8));
        }

        public static void Go()
        {
            var control = (byte)(Instructions.InByte(Control) & ControlWritable & ~ControlSpeaker);
            Instructions.OutByte(Control, (byte)(control | ControlGate));
        }

        public static bool Expired => (Instructions.InByte(Control) & ControlOut) != 0;
    }
}
