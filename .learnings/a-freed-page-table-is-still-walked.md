# A page table that is taken out is still walked until the TLBs are told

Established: 2026-12-31 (#240)

CPUs cache the upper levels of a page walk as well as finished translations. After the entry that leads to a table is cleared, a CPU may go on reading that table until its TLB entries for the address
space are dropped. So a table is given back after the shootdown, like the pages. `AddressSpace.UnmapFrames` keeps such tables on a list (`HeldTables`) until then.

The same goes for a mapping that failed half-way: another thread of the program may have used the pages that were there for a moment.

**Evidence:** Intel SDM vol. 3A, "Caching Paging-Structure Entries" and "Invalidation"; found by reading the code, never seen to go wrong.

**Apply:** when code clears a page-table entry, ask who can still hold what it led to. Mark an object free for others (`_mappedIn`, `_moving` in `MemoryObject`) only after the shootdown.
