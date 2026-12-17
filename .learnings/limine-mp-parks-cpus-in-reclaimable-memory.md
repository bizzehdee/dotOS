# Limine parks the other CPUs in bootloader-reclaimable memory

Established: 2026-12-17

With the MP request present, Limine starts every CPU and parks the others in a loop in its own memory,
reading `goto_address` from their `limine_mp_info`, which, like the MP response, is in
bootloader-reclaimable memory. Until each CPU has jumped to the kernel and left Limine's stack and page
tables, that memory must not be handed out: the kernel starts the other CPUs and waits for them before
`PhysicalMemory.ReclaimBootloaderMemory`. A CPU that never comes online is still parked there, so the wait
has a timeout and such a CPU is reported; the protocol gives no way to park it elsewhere.

**Evidence:** limine-protocol `PROTOCOL.md` (research/sources/limine-protocol-877c2d4), MP feature: the
parked processor polls `goto_address` and uses the `reserved` field for its own stack pointer; the
reclaimable memory types and responses are in the same document.

**Apply:** read before moving the reclaim earlier in `kmain`, or before adding CPU hot-plug.
