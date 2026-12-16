# What Limine base revision 6 leaves the riscv64 kernel to do

Established: 2026-12-16

On riscv64 Limine enters the kernel in S-mode with Sv48 paging, `sstatus = 0x200000000`, `stvec = 0`,
`gp = 0` and a stack in bootloader-reclaimable memory. What that means for the kernel:

- **Floating point is off** (`sstatus.FS = 0`). .NET code uses the F and D registers, so the entry
  stub sets FS to Initial before any C# runs.
- **No trap vector.** Until the kernel writes `stvec`, a trap jumps to address 0. Page faults reach
  S-mode: OpenSBI delegates them (`medeleg 0xf4b509` under QEMU).
- **The kernel image keeps its segment permissions.** A store to `.text` raises a store page fault
  (`scause` 15), and executing `.bss` an instruction page fault (12), so the write-code and
  execute-data scenarios work as on x64 and arm64.
- **The ISA comes only from the device tree.** S-mode cannot read `misa`, and Limine's DTB response
  is the only source. Under QEMU `virt` with ACPI enabled (the default), Ubuntu's edk2 2025.11 gives
  Limine no device tree, and the DTB response is absent. `run.sh` passes `-machine virt,acpi=off`.

**Evidence:** `research/sources/limine-protocol-877c2d4/PROTOCOL.md` ("riscv64" entry state). The
rest is from booting on QEMU 10.2.1 with OpenSBI 1.8.1 and edk2 2025.11 on 2026-12-16: a scratch
kernel's store to `_start` trapped with `scause 0xf`, and the riscv64 kernel saw a null DTB response
until QEMU ran with `acpi=off`, after which the CPU report filled in.

**Apply:** read before changing `src/Kernel/Hal/RiscV64/Entry.S` or the QEMU command line for riscv64,
and before relying on the device tree on a platform that boots with ACPI.
