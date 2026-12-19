# Hardware access ends with the capability it was made through

Established: 2026-12-19

An MMIO mapping or an x86 port grant made through a capability lasts only while that capability record stays in the
table it was made from. If it were tied to the object, a driver would keep its registers and ports after Device revoked
its capability, for as long as Device held its own. `KernelObject.CapabilityRemoved` gets the record, and
`CapabilityMoved` reports a move between tables, which is neither an addition nor a removal. The record is an identity
only: it may be freed as soon as the tree's lock drops.

Closing ports in a process running on another CPU needs that CPU to reload its TSS bitmap. A thread spinning in user mode
never switches, so the close ends with a TLB shootdown whose every target reloads its current process's bitmap.

A test cannot check this only by the process ending in a fault. Without the shootdown, the reader kept its ports for the
whole 2 s wait. It faulted later, when some switch reloaded its bitmap, so the process still ended `Faulted`.

**Evidence:** #54. With the shootdown removed, three `user-ioports` runs printed "ioports-withdrawn: the ports were still
open" and still exited 33; with it, the reader faulted at once in every run.

**Apply:** test revocation by asserting that the revoked thread never reports the access as still working, not only by how
the process ended. Tie any new hardware grant to the capability record (`CapabilityTree.Locate`, then check it is still
there after granting).
