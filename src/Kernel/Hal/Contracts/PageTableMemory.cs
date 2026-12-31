namespace DotKernel.Hal.Contracts
{
    // Where page-table code gets its frames and how it reaches them: the direct map's offset, and the
    // kernel's frame allocator behind two managed function pointers (a managed pointer needs no runtime
    // helper: .learnings/ilc-function-pointer-calls-need-helpers.md). The HAL stays independent of the
    // core this way. AllocateZeroedFrame returns a zeroed frame's physical address, or 0 when none is left.
    internal readonly unsafe struct PageTableMemory
    {
        public PageTableMemory(ulong directMapOffset, delegate*<ulong> allocateZeroedFrame, delegate*<ulong, void> freeFrame, delegate*<ulong> allocateZeroedPair = null)
        {
            DirectMapOffset = directMapOffset;
            AllocateZeroedFrame = allocateZeroedFrame;
            FreeFrame = freeFrame;
            AllocateZeroedPair = allocateZeroedPair;
        }

        public ulong DirectMapOffset { get; }

        public delegate*<ulong> AllocateZeroedFrame { get; }

        public delegate*<ulong, void> FreeFrame { get; }

        /// <summary>Two frames in a row, for a root and the program's beside it (x64, #113). 0 when there are none.</summary>
        public delegate*<ulong> AllocateZeroedPair { get; }

        public ulong* Table(ulong physical) => (ulong*)(DirectMapOffset + physical);
    }
}
