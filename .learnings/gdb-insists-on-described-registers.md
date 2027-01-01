# GDB insists on registers that the stub has to describe

Established: 2026-12-22, riscv64 added 2027-01-01 (#189)

For `i386:x86-64`, GDB takes a target description only if `org.gnu.gdb.i386.core` also holds the x87 registers (`st0`-`st7`,
`fctrl` to `fop`): without them it prints "Architecture rejected target-supplied description". The SSE feature is optional. Registers the stub cannot give are sent as `x` digits, which GDB shows as `<unavailable>`.
arm64's core feature has no such need.

On riscv64 it depends on the program file. Without one the integer registers are enough. With one, GDB compares the two: programs are built for
the `double` ABI, and it says `bfd requires flen 8, but target has flen 0` and drops the connection. `org.gnu.gdb.riscv.fpu`, all of it
unavailable, settles that. So test every change of the stub with a program file and without.

More facts about a stub on a serial line:
- GDB leaving is invisible. A new GDB starts with `qSupported`, acknowledging again, and expects the program to be stopped.
- GDB in batch mode cannot send an interrupt, so a test sends byte 3 on the socket itself.
- After a connection that failed, `attach <n>` goes on to process `<n>` of the machine GDB runs on. `set auto-connect-native-target off` stops
  that: pass it in every test or script that attaches.

**Evidence:** #61, GDB 17.1: `set tdesc filename` with the integer registers alone (rejected), with x87 (accepted) and with
both (accepted); `GdbServerTests.RealGdbAttachesAndReads` and `RealGdbNamesTheLineAnAppIsAt`.

**Apply:** read before changing `RegisterLayout` or `GdbServer`.
