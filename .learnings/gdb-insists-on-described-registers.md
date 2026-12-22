# GDB rejects an x64 target description without the x87 registers

Established: 2026-12-22

For `i386:x86-64`, GDB takes a target description only if `org.gnu.gdb.i386.core` also holds the x87 registers (`st0`-`st7`,
`fctrl` to `fop`): without them it prints "Architecture rejected target-supplied description". The SSE feature is optional. Registers the stub cannot give are sent as `x` digits, which GDB shows as `<unavailable>`.
arm64's and riscv64's core features have no such need.

Two more facts about a stub on a serial line:
- GDB leaving is invisible. A new GDB starts with `qSupported`, acknowledging again, and expects the program to be stopped.
- GDB in batch mode cannot send an interrupt, so a test sends byte 3 on the socket itself.

**Evidence:** #61, GDB 17.1: `set tdesc filename` with the integer registers alone (rejected), with x87 (accepted) and with
both (accepted); `GdbServerTests.RealGdbAttachesAndReads`.

**Apply:** read before changing `RegisterLayout` or `GdbServer`.
