# Free frames are already zero

Established: 2026-12-19

`FrameAllocator.TryAllocateContiguous` and `TryAllocate` do not zero what they hand out. Frames come back zeroed because
every free frame is zero: `PhysicalMemory.Initialise` zeroes the free ones at boot, `FreeOwned` zeroes a frame before it
is freed, and `ReclaimBootloaderMemory` zeroes reclaimed ranges first.

**Evidence:** #54. `TryAllocateContiguousFor` was documented as "zeroed frames" and `DmaAlloc` gives its memory to user
mode. Reading the allocator showed no zeroing; the invariant above is what keeps it from leaking data.

**Apply:** any path that frees a frame without `FreeOwned`'s zeroing, or adds frames to the allocator, must zero them
first, or DMA memory and every other allocation can carry old data.
