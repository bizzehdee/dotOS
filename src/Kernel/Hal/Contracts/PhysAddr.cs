namespace DotKernel.Hal.Contracts
{
    // A physical address (plan §3.1). A type of its own, so that a physical address cannot be used
    // where a virtual one is meant, or the other way round, without saying so. Pure: compiled into the
    // kernel and into tests/Host.
    internal readonly struct PhysAddr
    {
        public const ulong FrameSize = 4096;
        public const int FrameShift = 12;

        public PhysAddr(ulong value)
        {
            Value = value;
        }

        public ulong Value { get; }

        // The 4 KiB frame the address lies in.
        public ulong FrameNumber => Value >> FrameShift;

        public static PhysAddr FromFrame(ulong frame) => new(frame << FrameShift);
    }
}
