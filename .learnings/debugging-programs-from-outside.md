# Debugging a program from outside, through QEMU

Established: 2027-01-02 (#205)

- **GDB takes each virtual CPU for a thread.** With more than one, a step of a program ends in whatever the other CPU does, with a stray SIGTRAP. Programs
  are debugged on a machine with one CPU.
- **GDB takes a kernel for a Linux program (`show osabi`), and steps a riscv64 CPU in software then:** all breakpoints out, one at the next instruction, and `vCont;c`.
  An interrupt in between runs other code past every breakpoint. About one session in fifty missed a program's start. `set osabi none` has QEMU step (`vCont;s`).
- **The kernel's functions are only linker symbols in GDB.** `gdb.lookup_global_symbol` does not find `DotKernel_Kernel_…__CreateUser`;
  `gdb.parse_and_eval("(unsigned long)&NAME")` does.
- `add-symbol-file` and `remove-symbol-file` work inside the `stop()` of a breakpoint in Python. A program's pending breakpoints are set by that, before its first instruction.
- **Arguments are read from the registers of the calling convention at a function's first instruction** (`break *FUNCTION`): after the prologue they have moved.
- **GDB's `kill`, `detach`, `monitor` and, with breakpoints in the machine, `disconnect` are refused while the machine runs.** In a handler of `gdb_exiting` an `interrupt`
  comes too late, as no event is handled after it, and VS Code's SIGTERM can end the handler with a KeyboardInterrupt. QEMU talks to one debugger at a time and leaves the next
  in the queue with what it has sent: a second connection with `$k#6b`, made at the first stop, ends QEMU as soon as GDB is gone, even by SIGKILL.
- **GDB's debug adapter tells the editor of `internal=True` breakpoints too.**
- **The firmware reads a virtio console's port as well.** What `dk deploy` sent while the machine started was lost with the firmware, so it asks again until somebody answers.
- **An error in a script given with `-ix` or `-x` ends that script silently**, as far as an adapter shows: what comes after it is not run.

**Evidence:** `ProgramDebuggingTests`, `SdkTests.ADriverIsDebuggedWithOneStart`, and trials with GDB 17.1 on x64, arm64 and riscv64.

**Apply:** before changing `tools/gdb/programs.py`, `build/debug.sh --program` or `dk debug --outside`.
