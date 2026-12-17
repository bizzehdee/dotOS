# Limine's RSDP address is virtual from base revision 4, and every ACPI table is direct-mapped

Established: 2026-12-17

The Limine RSDP response's `address` is a **physical** address only at base revision 3. From base
revision 4 (the kernel asks for 6) it is the RSDP's **HHDM (virtual)** address again, so the kernel
subtracts the direct-map offset to get the physical address it walks the tables from.

From base revision 4 Limine also guarantees that the RSDP, RSDT, XSDT, every table they point to,
the FACS and the DSDT lie inside memory-map entries of type ACPI reclaimable, ACPI NVS or
reserved-mapped. The kernel's direct map covers all three (`KernelAddressSpace.InDirectMap`), so no
ACPI table needs a mapping of its own; `FirmwareTables` refuses any table outside those ranges.

The response itself lives in bootloader-reclaimable memory, so the address is copied before
`PhysicalMemory.ReclaimBootloaderMemory` (`FirmwareTables.Capture`).

**Evidence:** `research/sources/limine-protocol-877c2d4/PROTOCOL.md`, "Base Revision 3" ("RSDP address
is returned as physical (base revision 3 only)"), "Base Revision 4" (the HHDM additionally maps
reserved-mapped, ACPI reclaimable and ACPI NVS regions; the guarantee on where tables lie; "RSDP
address is returned as virtual (HHDM) again"), and the RSDP feature section. Confirmed on 2026-12-17:
subtracting the HHDM offset gives an RSDP that validates on QEMU q35 (`ACPI: RSDP revision 2, XSDT
with 6 tables`) and arm64 `virt` (9 tables).

**Apply:** read before changing the base revision, the RSDP request, or the ranges the direct map
covers.
