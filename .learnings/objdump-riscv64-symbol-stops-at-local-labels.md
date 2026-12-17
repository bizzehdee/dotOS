# llvm-objdump stops a riscv64 symbol at its first local label

Established: 2026-12-17

`llvm-objdump -d --disassemble-symbols=<name>` on a riscv64 kernel prints the function only up to its
first `.Lpcrel_hi…` label: the `auipc` relocation pairs leave local labels inside RyuJIT's functions,
and the disassembler treats each as the start of another symbol. A test that reads one function's
instructions that way silently sees a prefix of it. x64 and arm64 functions have no such labels.

**Evidence:** on 2026-12-17 `SpinLock__Unlock`'s store to `serving` was missing from
`--disassemble-symbols` output on riscv64; disassembling the whole image showed it after a
`.Lpcrel_hi` label.

**Apply:** a test that inspects one function disassembles the whole image and collects lines from the
function's label to the next label that does not start with `.L` (`LockCodeGenerationTests`). See also
`objdump-labels-aliased-functions-differently.md`.
