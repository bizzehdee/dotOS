# What the compiler hides from a debugger in an optimised app

Established: 2027-01-02 (#195)

- **A static field that the program never writes is a constant.** ILC sees the whole program and drops the reads and whatever depends on them, `volatile` or not.
  A debugger can change the memory, and nothing happens. A field that a debugger is to set needs a write in the program.
- **A line may have no code in the loop it stands in.** The first statement of a method shares its address with the method's start: a breakpoint on it is passed
  once per call, not once per round. A statement whose value goes straight into the next one belongs to that one's line.
- **Writes to volatile fields keep lines apart,** and `NoInlining` keeps a method there. `tests/UserPrograms/DebugApp` is written that way.
- **After stepping into a method GDB may stand on its second line:** it skips what it takes for the prologue, differently on each architecture.
- With `-x file` GDB goes on to the next command without waiting for `continue` to end. With `-ex` it waits.
