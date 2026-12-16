namespace DotKernel.Core.Mm
{
    // What giving a slot back to its slab did. Anything but Freed is a kernel bug the caller reports.
    internal enum SlabGiveResult
    {
        Freed,
        NotASlot,
        AlreadyFree,
    }
}
