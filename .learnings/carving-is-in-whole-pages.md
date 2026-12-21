# Hardware is carved in whole pages, and a carving blocks carvings inside it

Established: 2026-12-21

`HardwareCreate` carves MMIO in 4 KiB pages, and `HardwareRegistry` refuses any carving that overlaps one still held.
Two consequences:

- Devices whose registers share a page get one carving between them. On arm64 QEMU `virt`, the virtio-mmio slots are
  0x200 apart, so all but the first in each page are refused.
- A range cannot be carved again in pieces while it is carved whole. Pci enumerates through the whole ECAM window, so
  it must give the window back (`DeviceContext.Release`, which has Device revoke and close its carving) before each
  function's configuration page can be carved.

A memory object, such as a firmware-table copy, is move-only: it cannot be duplicated to give a driver a child, so Device
asks the kernel for a fresh copy at each bind.

**Evidence:** #52. dt-platform's arm64 run logged `device: refused a resource of node n: 7` for the second and later
virtio-mmio slots; acpi-platform's first bind failed with status 7 duplicating the firmware copy.

**Apply:** carve a bus's window, use it, and release it before carving inside it. Expect one carving per page.
