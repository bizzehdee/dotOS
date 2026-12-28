# Each size of object that a program uses takes 256 KiB of heap, and a capability

Established: 2026-12-26

The user runtime's heap has 32 size classes for objects up to 8 KiB, and gives each class segments of 256 KiB. A segment stays as long
as one object in it lives, and each is a memory object, so also a capability. A program with little data but objects of many sizes can
so need 5 to 8 MiB, and it ends with "out of memory" while almost nothing in its heap is in use. A collection does not help.

**Evidence:** #76. `fat32` held under 1 MiB of data. With a driver's 8 MiB it lost about 8 KiB of free quota with each request, and
ended after 800. With 16 MiB the same test levelled off with 7 MiB free, and with 57 capabilities instead of 36.

**Apply:** before looking for a leak, watch `CurrentProcess.MemoryLeft` over many requests: a leak goes on, this levels off. Then give
the program more memory and capabilities, or let it use fewer sizes of objects.

**Also seen:** 2026-12-28, #87. `usb-net` made an array of the length of each frame, and ended after 986 lengths. Arrays for what comes from outside should have a few fixed sizes, as those of `UsbLink` now do.
