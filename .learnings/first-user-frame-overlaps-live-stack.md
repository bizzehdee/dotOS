# The first user-mode frame overlaps the thread's own live stack frames

Established: 2026-12-17

A user thread enters user mode from the top of its own kernel stack: `dk_thread_trampoline` calls
`dk_thread_entry`, which calls the thread's start function, which calls `IHalContext.EnterUser`. Those
frames sit within the top few hundred bytes of the stack, exactly where the trap frame for the return to
user mode must go (a trap from user mode later builds its frame at the same place, the stack's top). Writing
that frame in place, with `*frame = default` in C#, zeroed a live return address: on x64 the zeroing helper
(`SpanHelpers.ClearWithoutReferences`) returned to address 0.

**Evidence:** the first `user-threads` run on x64, 2026-12-17: `#PF ... execute of 0x0000000000000000` in
kernel mode, with `rdi` and `r12` both the frame address and `rsi` = 0xb8, the frame's size; the
disassembly of `X64Context.EnterUser` showed the call to `ClearWithoutReferences` on the frame.

**Apply:** build such a frame in a C# local and let the assembly copy it to the stack top from the highest
word down (memmove's order when the destination is above the source), touching no stack until it is done,
as `dk_x64_enter_user`, `dk_arm64_enter_user` and `dk_riscv64_enter_user` do. The same holds for anything
else that writes near the top of the stack it is running on.
