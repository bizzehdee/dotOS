namespace DotKernel.Hal.X64
{
    // The IDT vector map above the 32 exceptions (docs/toolchain.md, "Interrupts and time").
    internal static class X64Vectors
    {
        // The legacy 8259 pair, remapped here and masked: anything arriving is spurious.
        public const int LegacyPicFirst = 0x20;
        public const int LegacyPicLast = 0x2F;

        // Device interrupts routed through an IOAPIC, allocated in order.
        public const int DeviceFirst = 0x30;
        public const int DeviceLast = 0xEF;

        public const int LocalTimer = 0xF0;

        // The one IPI (#24); the kernel says why in the target's CpuLocal.
        public const int Ipi = 0xF1;
        public const int LocalError = 0xFE;

        // The LAPIC's spurious vector: its low four bits must be 1 on older parts, and it gets no EOI.
        public const int Spurious = 0xFF;
    }
}
