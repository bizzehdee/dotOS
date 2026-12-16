# RyuJIT's riscv64 frame record is arm64's shape, not the RISC-V convention

Established: 2026-12-16

RyuJIT (ILC 11.0.1) gives every riscv64 function that saves `ra` this prologue:

```
addi sp, sp, -N
sd   s0, 8(sp)
sd   ra, 16(sp)
addi s0, sp, 8
```

So `s0` points at `{ caller's s0, return address }`, as `x29` does on arm64. The usual RISC-V
convention (GCC, Clang) has `s0` point above the saved pair, with `ra` at `s0 - 8`. The record is
only 8-byte aligned. Leaf functions build none.

**Evidence:** all 48 `ra`-saving functions in `out/riscv64/probe/probe.o` on 2026-12-16; the other 4
were leaf stubs. The riscv64 panic backtraces walk this chain from `_start` up.

**Apply:** `Hal/RiscV64/RiscV64Trap.cs` walks records at `[s0]` and `[s0 + 8]` with 8-byte
alignment, and the assembly routines that can trap build the same shape. A walker that assumes the
RISC-V convention reads the wrong slots.
