# Destroying an address space frees every frame it maps, memory objects' included

Established: 2026-12-17

`AddressSpace.Destroy` walks the user half with `HalMmu.DestroyUserHalf` and frees every leaf frame owned by
`FrameOwner.Process(Owner)`. A memory object mapped into a space owns its frames under that same owner, since mapping
hands them to the space's process (P4). So destroying the space freed the object's frames, and the object freed them
again when its capability was closed. That happened when a parent mapped a memory object into a child and the child
ended first.

**Evidence:** the first `user-spawn` run, 2026-12-17: `panic: frame freed twice` with the backtrace
`MemoryObject.FreeFrames` ← `MemoryObject.Unreferenced` ← `CapabilityTree.ReleaseRemoved` ← `Process.Reclaim`, on
every architecture, after the child had exited.

**Apply:** frames that something other than the space frees must leave the page tables before `DestroyUserHalf`
runs. `AddressSpace` keeps a list of the memory objects mapped in it, and `Destroy` unmaps their pages without freeing
them (`DetachMemoryObjects`). Anything new that maps frames it does not give to the space (shared memory, device
memory) needs the same treatment.
