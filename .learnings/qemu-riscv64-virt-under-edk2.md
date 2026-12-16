# QEMU riscv64 `virt` with edk2: what to expect

Established: 2026-12-16

With QEMU 10.2.1, OpenSBI 1.8.1 (`-bios default`) and Ubuntu's edk2 2025.11 as pflash:

- **Semihosting works from S-mode.** `-semihosting` lets the kernel end QEMU with any status
  through `SYS_EXIT`, as on arm64, without mapping the `sifive,test0` device at `0x100000`.
  OpenSBI then also uses semihosting as its own console; its banner still reaches QEMU's stdout.
- **ACPI hides the device tree** from the boot loader; see `limine-riscv64-entry-state.md`.
- **edk2 leaves the console mid-line.** Its last output is
  `Press ESCAPE within 5 seconds for boot options ` with no newline, so the kernel's first line
  would share it. The kernel prints an empty line right after its console is set up.
- **The boot takes about 5 s longer** than x64 and arm64, for that prompt.

**Evidence:** boots of the riscv64 test image on 2026-12-16; `BootTests` failed on the first riscv64
line until the kernel started with a newline.

**Apply:** read before changing the riscv64 QEMU command line or the emulator exit.
