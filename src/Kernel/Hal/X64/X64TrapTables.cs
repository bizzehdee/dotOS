using System.Runtime.InteropServices;

namespace DotKernel.Hal.X64
{
    // Where Hal/X64/TrapTables.S put the trap tables; the layout matches dk_x64_trap_table_addresses.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct X64TrapTables
    {
        public byte* CpuBlocks;
        public IdtGate* Idt;
        public ulong DoubleFaultStackTop;
        public ulong NmiStackTop;
        public ulong MachineCheckStackTop;

        // The entry stubs for vectors 0-255, in vector order.
        public ulong* Stubs;

        // The pages of the code that enters and leaves user mode.
        public ulong EntryTextStart;
        public ulong EntryTextEnd;
    }

    // The 64-bit TSS (Intel SDM Vol. 3A, 8.7).
    [StructLayout(LayoutKind.Explicit, Size = 104)]
    internal struct TaskStateSegment
    {
        [FieldOffset(4)] public ulong Rsp0;
        [FieldOffset(36)] public ulong Ist1;
        [FieldOffset(44)] public ulong Ist2;
        [FieldOffset(52)] public ulong Ist3;
        [FieldOffset(102)] public ushort IoMapBase;
    }

    // One 64-bit IDT gate descriptor (Intel SDM Vol. 3A, 6.14.1).
    [StructLayout(LayoutKind.Sequential)]
    internal struct IdtGate
    {
        public ushort OffsetLow;
        public ushort Selector;
        public byte Ist;
        public byte TypeAttributes;
        public ushort OffsetMiddle;
        public uint OffsetHigh;
        public uint Reserved;
    }
}
