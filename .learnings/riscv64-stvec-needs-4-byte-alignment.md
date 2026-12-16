# riscv64: a trap entry must be 4-byte aligned, which RVC does not guarantee

Established: 2026-12-16

`stvec` holds the trap entry address in bits 63–2 and the mode in bits 1–0. With compressed
instructions (RVC, on in ILC's riscv64 objects and in the kernel's assembly), a label can sit on any
even address. A label at an address ending in 2 sets the mode bits, the hardware drops them, and the
trap lands two bytes early, in the middle of the previous instruction.

**Evidence:** a scratch riscv64 kernel on 2026-12-16 hung after its first trap until the handler
label got `.balign 4`; it then printed `scause 0xf` and exited.

**Apply:** put `.balign 4` before every address written to `stvec` (`Hal/RiscV64/TrapEntry.S`
does). The same holds for any CSR that takes an address with mode bits.
