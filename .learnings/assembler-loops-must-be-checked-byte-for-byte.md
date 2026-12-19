# Rewrite repetitive assembly with loops, then compare the bytes

Established: 2026-12-19

GNU-style `.irp` loops, `.set` counters and recursive `.macro`s, which clang's integrated assembler supports, can
replace a run of saves or checks without changing a single byte. Some details matter:
- A `.set` symbol can be reassigned and used as an immediate offset (`\op \reg, .Leach_offset(\base)`).
- A macro argument given as a quoted string (`LEAF name, "mov %cr0, %rax"`) arrives without its quotes.
- A recursive macro can step through register pairs, using `.ifnb` to stop.
- A restore in the reverse order of its save needs a descending offset; reordering it would change the bytes.

**Evidence:** #114. Each rewritten object under `src/Kernel/Hal/<Arch>` gave the same `llvm-objdump -s -r` output and
symbols as before, on x64, arm64 and riscv64. The script that checked it assembled every `.S` without `-g`, so
line-number debug info could not differ.

**Apply:** after a mechanical rewrite of assembly, assemble before and after without `-g` and compare section contents,
relocations and symbols. When an image is held in a data section (`UserTest.S`), disassemble that section between its
start and end symbols. Ignore objdump's `#`/`//` address comments and PC-relative targets, which move with any
deletion.
