namespace DotKernel.Core.Mm
{
    // What freeing a frame did. Anything but Freed is a kernel bug the caller reports.
    internal enum FrameFreeResult
    {
        Freed,
        AlreadyFree,
        OutOfRange,

        // A Reserved frame: not RAM the allocator manages.
        NotManaged,

        // Owned by someone other than the caller named.
        NotOwner,
    }
}
