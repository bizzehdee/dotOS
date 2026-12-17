# QEMU riscv64 `virt`: which interrupt controller serves S-mode

Established: 2026-12-17

The device tree QEMU 10.2.1 gives (through edk2, with `acpi=off`) describes the interrupt controllers
per `aia=` mode, and the kernel must pick the one that serves the boot hart's **S-mode**:

- `aia=none` (default): one PLIC, `compatible = "sifive,plic-1.0.0", "riscv,plic0"`, `riscv,ndev` 95,
  `interrupts-extended = <&cpu0_intc 11 &cpu0_intc 9>`: context 0 is hart 0's M-mode, **context 1** its
  S-mode. Devices have one-cell specifiers (`interrupts = <10>` for the UART).
- `aia=aplic`: **two** `riscv,aplic` nodes. The M-level domain at `0x0C000000` has
  `interrupts-extended <&intc 11>`, `riscv,children` and `riscv,delegation`; the S-level domain at
  `0x0D000000` has `interrupts-extended <&intc 9>` (direct mode). Devices point at the S-level one and
  have two-cell specifiers (`<10 4>`: source, level high).
- `aia=aplic-imsic`: the same two APLICs, but with `msi-parent` instead of `interrupts-extended`; the
  S-level APLIC's parent is the IMSIC at `0x28000000` (`riscv,imsics`, `interrupts-extended <&intc 9>`,
  `riscv,num-ids` 255), the M-level one's the IMSIC at `0x24000000` (`<&intc 11>`).

So the rule that works for all three: the boot hart's `cpu` node has a `riscv,cpu-intc` child; a
controller (or, for an MSI-mode APLIC, its `msi-parent` IMSIC) serves S-mode when its
`interrupts-extended` holds the pair `<that phandle 9>`, and the pair's position is the context, IDC
or interrupt file. `/cpus` `timebase-frequency` is 10 MHz; `-cpu rv64` reports Sstc.

**Evidence:** device trees dumped on 2026-12-17 with `qemu-system-riscv64 -machine
virt,acpi=off,aia=<mode>,dumpdtb=…` and decoded; the kernel's boot lines `interrupts: PLIC, 95 inputs`,
`APLIC, 96 inputs, direct delivery` and `APLIC + IMSIC, 96 inputs, MSI delivery`, and UART bytes on
source 10 under each.

**Apply:** read before changing how riscv64 finds its interrupt controller or before testing on a
board, whose tree may name contexts differently.
