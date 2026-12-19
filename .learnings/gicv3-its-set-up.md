# Setting up the GICv3 ITS

Established: 2026-12-19

What the ITS needs that is easy to get wrong (GIC architecture specification IHI 0069, chapters 5, 6 and 12):

- The LPI configuration table is `2^IDbits - 8192` bytes (one byte per LPI, indexed from 8192), with IDbits taken from
  GICR_PROPBASER and no larger than GICD_TYPER's. The pending table is `2^IDbits / 8` bytes and must be 64 KiB aligned.
- PROPBASER and PENDBASER may only be written while GICR_CTLR.EnableLPIs is 0, and on many implementations it cannot be
  cleared once set. LPIs already on at boot mean no ITS.
- Each GITS_BASER has a fixed type (1 devices, 4 collections) and entry size. Its page size reads back as written only
  when supported: probe 4, 16 and 64 KiB before allocating.
- GITS_TYPER.PTA says whether a collection names its redistributor by physical address (bits 51:16) or by
  GICR_TYPER.Processor_Number shifted to bits 31:16.
- A table register that reads back non-shareable belongs to a GIC that does not snoop: make the table non-cacheable to it
  and clean every CPU write to it.
- 64-bit GIC registers take two 32-bit accesses, low word first.

QEMU `virt` gives an ITS under `gic-version=3` and a GICv2m frame under `gic-version=2`, listed in the MADT (types 0xF and
0xD) under ACPI. A PCI device's ITS device id is its requester id there.

**Evidence:** #54. The arm64 `hardware` scenario takes three MSIs from edu through the ITS (GICv3) and through GICv2m
(GICv2), both with ACPI. `InterruptTests` boots both versions with `acpi=off` too, and the boot line names the ITS or GICv2m found from the device tree.

**Apply:** read before changing `Hal/Arm64/GicIts.cs` or `GicV2m.cs`, or before driving an ITS on real hardware, where
IORT or `msi-map` may translate requester ids.
