# What a Raspberry Pi 3 lacks that every other arm64 machine here has

Established: 2026-12-31 (#128, #130)

- **No PSCI.** The other CPUs wait in loops of the firmware's, in the first page of memory, for an address in `cpu-release-addr`. A CPU cannot be
  stopped and started again, so CPU hot-plug and sleep are refused, and turning off or restarting needs another way (the watchdog).
- **Addresses in the device tree are the bus's.** `0x7E201000` is `0x3F201000` for the CPU, through `ranges` of `/soc`. Use
  `FlattenedDeviceTree.TryFindRegisters`; `TryReadReg` gives what is written there.
- **`serial0` is not the console.** `stdout-path` names the mini-UART on a Pi 3 and Zero 2 W, and the PL011 goes to Bluetooth. The boot shim takes the
  PL011 to the header's pins; `raspi3b` has it on its first `-serial`.
- **Always four CPUs in QEMU**, so the `preempt` scenario, which needs one, cannot run there. No PCI either.
- **`kaslr-seed` must be wiped** by who uses it: programs can read the device tree.
- **`ld.lld --fix-cortex-a53-843419` does nothing for C# code**: ILC's objects have no mapping symbols (`$x`), and lld passes over such sections. `dk-a53` works around that erratum
  and 835769 after linking (#244).

**Evidence:** `bcm2710-rpi-3-b.dtb` of raspberrypi/firmware 1.20260915; `RaspberryPiTests` on QEMU 10.2.1. Nothing here was tried on a board.

**Apply:** read before any driver for these boards, and before reading `reg` of a node below a bus.
