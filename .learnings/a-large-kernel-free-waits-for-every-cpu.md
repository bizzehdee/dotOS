# Freeing a large kernel object waits for every CPU

Established: 2026-12-24

`Kernel.Free` of an object larger than a heap slot unmaps it, and on x64 and riscv64 that waits until every other CPU has dropped
the pages from its TLB. A CPU that waits for a spinlock has interrupts masked and cannot answer. So `Kernel.Free` of anything that can
be large hangs the system when it is called under a spinlock and another CPU wants that lock. An array that grows is small in most
tests and large on a busy system.

`KernelHeap.FreeLarge` panics when interrupts are masked, so the mistake shows on every run and every architecture. The check cannot
be in `TlbShootdown`: the scheduler frees a finished thread's stack with interrupts masked and no lock held, which is safe.

**Evidence:** #158. `CapabilityTable.Grow` freed its old arrays under the capability tree's lock. 15 of 16 boots hung in silence once
a process held enough capabilities. GDB on the hung guest (`run.sh … -- -gdb tcp:127.0.0.1:<port>`, `thread apply all bt`) named both
CPUs' places at once.

**Apply:** under a lock, put what is to be freed aside and free it after the release, as `CapabilityTable.FreeOutgrown` does. When a
guest stops without a word, look at the backtraces of all its CPUs first.
