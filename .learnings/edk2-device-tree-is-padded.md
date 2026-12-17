# edk2's arm64 device tree: only without ACPI, and padded past 1 MiB

Established: 2026-12-17

On QEMU arm64 `virt` with Ubuntu's edk2 (`edk2-aarch64-code.fd`), Limine answers the device tree request
**only when QEMU runs with `acpi=off`**. With ACPI (QEMU's default), edk2 installs the ACPI tables and
no device tree, on GICv3 and GICv2 alike. So the kernel sees exactly one platform description: ACPI by
default, the device tree under `-machine virt,acpi=off`.

The blob it then reports has `totalsize` = `0x101000` (1 MiB + 4 KiB), although its structure and
strings blocks end below 8 KiB: QEMU builds the tree in a 1 MiB buffer and edk2 adds a page. A size
limit of 1 MiB rejects it. `FirmwareTables` accepts up to 16 MiB, copies only up to the end of the
last block (`FlattenedDeviceTree.UsedSize`) and rewrites `totalsize` in the copy.

**Evidence:** boots on 2026-12-17 of the arm64 test image under `-machine virt,gic-version=3`,
`virt,gic-version=2` (no device tree response) and `virt,gic-version=3,acpi=off` (a response). The
header fields read under `acpi=off`: magic `0xd00dfeed`, totalsize `0x00101000`, structure at `0x40`
size `0x1b84`, strings at `0x1bc4` size `0x1f7`, version 17, last compatible 16.

**Apply:** read before changing how the device tree is kept, its size limit, or the arm64 QEMU
machine options.
