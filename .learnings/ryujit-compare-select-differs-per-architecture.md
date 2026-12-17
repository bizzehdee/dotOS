# RyuJIT compiles `n < count ? n : 0` without a branch on x64 and arm64, but with one on riscv64

Established: 2026-12-17

Written as a plain comparison, the syscall number's clamp (`Core/Syscalls/SyscallTable.Clamp`) compiled to
`cmov` on x64 and `csel` on arm64, but to a conditional branch on riscv64, which has no conditional select in
RV64GC. A branch is what a Spectre v1 mitigation must avoid, since the CPU can mispredict it. The clamp is
therefore written with arithmetic shifts and masks, which compile to straight-line code on all three.

**Evidence:** a mutation of `Clamp` on 2026-12-17 (`if (number < count) return number; return 0;`), rebuilt for
every architecture: `SyscallCodeGenerationTests` failed on riscv64 only, and the disassembly showed `bltu`
there and `cmov`/`csel` on the others.

**Apply:** do not rely on the JIT choosing a conditional select for code whose point is having no branch; write
the mask out, and pin it with a code-generation test that reads every architecture's kernel.
