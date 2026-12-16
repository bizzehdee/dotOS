# Physical frame 0 can be usable memory

Established: 2026-12-16

From Limine base revision 3, the memory map may list physical address 0 as usable: under QEMU q35 with
OVMF the first x64 entry is `0x0000000000000000-0x0000000000086fff usable`. The protocol only kept
0–0x1000 out of usable memory for base revisions up to 2.

**Evidence:** the x64 boot report's memory map on 2026-12-16;
`research/sources/limine-protocol-877c2d4/PROTOCOL.md`, "Memory Map Feature" ("For base revisions
<= 2, memory between 0 and 0x1000 is never marked as usable memory").

**Apply:** `Core/Mm/FrameAllocator.cs` never hands out frame 0, so a zero `PhysAddr` can mean
"none" and a null-pointer bug cannot land on a real frame. Keep that if the allocator is replaced.
