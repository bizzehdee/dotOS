# What Limine base revision 6 leaves the arm64 kernel to do

Established: 2026-12-16

On aarch64, Limine (base revision 6, no paging-mode request) enters the kernel with the MMU on,
a 4 KiB granule and 4-level paging (`TCR_EL1.T0SZ = 16`), at EL1 or at EL2 with VHE. Two things
a "hello" kernel needs are not set up, and a third matters once traps do:

- **FP/SIMD is off** (`CPACR_EL1 = 0`). ILC copies structs through SIMD registers (the probe's
  large-struct copy compiles to `ldp`/`stp` on `q16`/`q17`), and floating point needs them too, so
  such code traps unless the entry stub sets `CPACR_EL1.FPEN` first. The minimal kernel itself has
  no SIMD instruction yet (2026-12-16).
- **No MMIO is mapped.** From base revision 3 the higher-half direct map covers only memory-map
  entries, not device memory, so the PL011 at physical `0x0900_0000` is unreachable. TTBR0 is the
  kernel's from revision 1. The entry stub maps the UART's page through TTBR0 at its physical
  address, with Device-nGnRnE (`MAIR_EL1` Attr2, which Limine leaves unused).
- **The kernel runs on `SP_EL0`.** From base revision 6 every PSTATE field except DAIF is 0, so
  `PSTATE.SP = 0`. An exception taken to the current EL always switches to `SP_ELx`, which Limine
  leaves undefined, so an exception would save its frame through an undefined stack pointer. The
  entry stub runs `msr spsel, #1` before it loads the boot stack; a trap's saved `pstate` then
  ends in `…5` (EL1h; `…9`, EL2h, at EL2) instead of EL1t or EL2t.

At EL2 with VHE the `*_EL1` register names reach the EL2 registers, but `AT` and `TLBI` need their
EL2 forms (`at s1e2r`, `tlbi alle2`).

**Evidence:** `research/sources/limine-protocol-877c2d4/PROTOCOL.md` ("aarch64" entry machine
state, "all other `PSTATE` fields are set to 0"; base revisions 1 and 3). The `SP_EL1` choice was
confirmed by the trap dump's `pstate 0x00000000600003c5` (EL1h) on cortex-a72 on 2026-12-16. The
rest was confirmed by booting `out/disk-test.img` on QEMU `virt` with cortex-a72 on 2026-12-16:
"Hello from C#" over the PL011, then exit status 33.

**Apply:** read before changing `src/Kernel/Hal/Arm64/Entry.S`, before raising the base revision,
and before adding a paging-mode request, which changes T0SZ.
