namespace DotKernel.Hal.X64
{
    // The legacy 8259 pair (ICH9 datasheet, "8259 Interrupt Controllers"). The kernel uses the APICs, so
    // the pair is remapped off the exception vectors (a spurious IRQ 7 or 15 would otherwise look like
    // an exception) and then masked. ICW1 clears the masks, so masking comes last.
    internal static class LegacyPic
    {
        private const ushort MasterCommand = 0x20;
        private const ushort MasterData = 0x21;
        private const ushort SlaveCommand = 0xA0;
        private const ushort SlaveData = 0xA1;
        private const ushort DelayPort = 0x80;          // POST code port: a write takes about 1 us
        private const byte Icw1InitialiseWithIcw4 = 0x11;
        private const byte Icw3SlaveOnIrq2 = 0x04;
        private const byte Icw3SlaveIdentity = 0x02;
        private const byte Icw4Mode8086 = 0x01;
        private const byte MaskAll = 0xFF;
        private const byte NonSpecificEoi = 0x20;

        public static void RemapAndMask(byte vectorBase)
        {
            Write(MasterCommand, Icw1InitialiseWithIcw4);
            Write(SlaveCommand, Icw1InitialiseWithIcw4);
            Write(MasterData, vectorBase);
            Write(SlaveData, (byte)(vectorBase + 8));
            Write(MasterData, Icw3SlaveOnIrq2);
            Write(SlaveData, Icw3SlaveIdentity);
            Write(MasterData, Icw4Mode8086);
            Write(SlaveData, Icw4Mode8086);
            Write(MasterData, MaskAll);
            Write(SlaveData, MaskAll);
        }

        // A spurious IRQ 15 comes through the master's cascade input, which then needs its EOI; a
        // spurious IRQ 7 needs none.
        public static void AcknowledgeSpuriousFromSlave() => Instructions.OutByte(MasterCommand, NonSpecificEoi);

        // Old PICs need time between initialisation words.
        private static void Write(ushort port, byte value)
        {
            Instructions.OutByte(port, value);
            Instructions.OutByte(DelayPort, 0);
        }
    }
}
