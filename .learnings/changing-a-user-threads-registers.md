# Changing a user thread's registers: sysretq, the TLS register and who applies it

Established: 2026-12-18 (#41)

Three things break silently when the kernel writes a stopped user thread's registers (`ThreadSetState`,
`ExceptionReply`):

- **x64 `sysretq` loads `rcx` and `r11` from rip and RFLAGS.** The trap exit (`Hal/X64/TrapEntry.S`) returns from a
  syscall frame (vector `SYSCALL_VECTOR`, 0x100) with `sysretq`. Any `rcx` or `r11` written into such a frame is
  lost, and the thread still lands at the right pc, so nothing looks wrong. `X64Trap.WriteUserRegisters` therefore
  gives a syscall frame another vector, so it returns through `iretq`. Nothing else reads the vector after dispatch.
- **The TLS register is outside the frame on x64 (FS base) and arm64 (`TPIDR_EL0`).** It is saved into
  `KernelThread.UserThreadPointer` only when the thread switches out. A thread that has just marked itself stopped
  may not have switched out yet, so a value written then would be overwritten by the switch, and a value read then
  could be stale. arm64 user code can write `TPIDR_EL0` itself. So a stopping or faulting thread saves its TLS register
  first, and a written value is applied by the thread itself as it resumes (`PendingThreadPointer`). riscv64's `tp`
  is `x4`, in the frame.
- **The frame must not change while the thread uses it.** Stopping, resuming and leaving an exception call all
  happen under `ThreadControl.Lock`, the same lock the state calls hold.

**Evidence:** `user-suspend` redirects a thread stopped on its way out of `NotifyWait` to a function that signals
through its fourth argument register (`rcx` on x64). With the vector change disabled, the scenario hung on x64 on
2026-12-18, because the signal went to a handle made of the pc. With the change, it passes on all three
architectures.

**Apply:** any new path that writes a user frame goes through `HalTrap.WriteUserRegisters` and
`UserRegisters.IsValid`. A new architecture must say how its syscall return treats registers. A TLS value is never
written into a thread that might still be running.
