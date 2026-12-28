# With a shared list of work, a call can return before its own part is done

Established: 2026-12-28

`CapabilityTree` once put what it removed on one list for all CPUs and released it after dropping its lock. With two CPUs in there, one took the other's
entries, and the other found the list empty and returned while its object was still being released. `CapClose` and `CapRevoke` then came back with the
registers still mapped and the carved range still taken. Work that a call promises to have finished goes on a list of its own.

How it showed: a second carve of a range that had just been closed was refused with `MissingRights`, about once in 50 boots under load. `pci` then said
`did not look at slot 2:0: 4`, or a card came without a resource. Seen from user mode, closing and carving again looks strictly ordered, so reading that
code finds nothing.

Still possible: two calls about the same object. A revocation does not wait for a holder that is closing its own capability at that moment.

**Evidence:** #176, `CapabilityTreeTests.NothingIsLeftOfAnObjectWhenItsLastCapabilityIsGone`: 64 of 400,000 calls came back early before the change.
