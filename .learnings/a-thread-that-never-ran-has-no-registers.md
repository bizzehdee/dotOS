# A thread that was suspended before it ever ran has no registers to read

Established: 2027-01-02 (#204)

- `ThreadSuspend` works on a thread that is not started: after `ThreadStart` it stops on its first way to user mode, before its first instruction. But its registers
  are in the frame of its last trap from user mode, and it has had none. `ThreadGetState` answers `WouldBlock` until it traps.
- A debugger that wants it stopped at its first instruction puts a breakpoint there while it is suspended, resumes it, and takes the breakpoint out again. The exception
  port has to be bound before.
- The loader knows the entry, and only a program's creator can tell it: the address is random (#189).

**Evidence:** `Scheduler.EnterUserMode`, `ThreadControl.IsStopped`; `SdkTests.AnAppIsDebuggedWithOneStart` on x64, arm64 and riscv64.

**Apply:** to anything that looks at a program before it runs, such as a debugger for drivers and subsystems (#205).
