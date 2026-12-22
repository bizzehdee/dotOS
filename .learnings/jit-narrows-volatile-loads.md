# The JIT narrows a volatile load to the bytes its caller uses

Established: 2026-12-22

`(Volatile.Read(ref *(uint*)address) & 0xFF) == 0xED`, once inlined, compiles on x64 to a one-byte compare with memory
(`cmpb $-0x13, (%rax)`). Volatile orders an access and keeps it from being dropped; it does not fix its width. For memory
that is harmless. A device register often answers only full-width accesses, so the read gives something else.

**Evidence:** #148. A driver from the `dk-driver` template refused QEMU's `edu`, whose id printed correctly when the whole
value was used. `edu-driver` has the same comparison and worked, probably because its register block has two real classes, so
the call is not inlined. A driver that works is therefore no proof.

**Apply:** a register read goes through assembly (the kernel) or a `NoInlining` accessor that returns the whole value
(`RegisterWindow`). `RegisterWidthTests` guards it.
