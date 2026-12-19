# A child's memory objects stay with whoever mapped them into it

Established: 2026-12-19

`MemMap` into another process's space hands the frames and their charge to that process, but the capability stays
with the caller. When the caller closes it, or ends, the object is released, unmaps itself and frees its frames, even
while the child is running from them. A memory object maps at most once, and `CapGrant` refuses memory objects. So a
creator can neither keep the child's pages mapped in its own space nor give the child the capability to its own
image.

**Evidence:** `MemoryObject.Map` and `Unreferenced`, and `CapabilityTree.Derive` refusing move-only objects, read for #48.
#115's `user-spawn` keeps its child's code object until the child has ended for the same reason.

**Apply:** a loader keeps every memory object of a child until the child has ended (`ChildProcess.Wait` closes them).
A creator that ends first takes its children's code with it, so Init stops what it started before it exits.
