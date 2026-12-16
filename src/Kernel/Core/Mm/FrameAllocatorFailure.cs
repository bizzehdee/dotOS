namespace DotKernel.Core.Mm
{
    // Why FrameAllocator.TryInitialise could not build an allocator.
    internal enum FrameAllocatorFailure
    {
        None,
        NoMemoryMap,
        NoUsableMemory,
        NoRoomForBitmap,
    }
}
