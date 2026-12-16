namespace DotKernel.Hal.Contracts
{
    // A virtual address (plan §3.1): its own type, like PhysAddr, so the two cannot be mixed up.
    // Pure: compiled into the kernel and into tests/Host.
    internal readonly struct VirtAddr
    {
        public VirtAddr(ulong value)
        {
            Value = value;
        }

        public ulong Value { get; }
    }
}
