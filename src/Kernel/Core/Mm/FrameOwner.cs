namespace DotKernel.Core.Mm
{
    // Who a physical frame belongs to (plan P4): exactly one owner at a time. A 32-bit value, so the
    // owner table costs 4 bytes per frame: a 4-bit kind and a 28-bit id. Pure: compiled into the kernel
    // and into tests/Host.
    internal readonly struct FrameOwner
    {
        private const int KindShift = 28;
        private const uint IdMask = (1u << KindShift) - 1;

        private readonly uint _value;

        private FrameOwner(FrameOwnerKind kind, uint id)
        {
            _value = ((uint)kind << KindShift) | (id & IdMask);
        }

        // Not RAM the allocator manages: firmware regions, the kernel image, MMIO, frame 0.
        public static FrameOwner Reserved => new(FrameOwnerKind.Reserved, 0);

        public static FrameOwner Free => new(FrameOwnerKind.Free, 0);

        // The kernel itself: page tables, the heap, the allocator's own tables.
        public static FrameOwner Kernel => new(FrameOwnerKind.Kernel, 0);

        public FrameOwnerKind Kind => (FrameOwnerKind)(_value >> KindShift);

        public uint Id => _value & IdMask;

        public uint Value => _value;

        // A process's frame; nothing creates one before user processes (M6).
        public static FrameOwner Process(uint id) => new(FrameOwnerKind.Process, id);

        // A device's frame, held through its one driver; nothing creates one before drivers (M9).
        public static FrameOwner Device(uint id) => new(FrameOwnerKind.Device, id);

        public static FrameOwner FromValue(uint value) => new((FrameOwnerKind)(value >> KindShift), value & IdMask);

        public bool Is(FrameOwner other) => _value == other._value;
    }
}
