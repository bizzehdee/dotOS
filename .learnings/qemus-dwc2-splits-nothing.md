# QEMU's DWC2 splits nothing, and does not stop where a board does

Established: 2026-12-31 (#132)

What works on `raspi3b` can still fail on every Raspberry Pi 3, whose ports are all behind a high speed hub:
- **No split transactions.** `HCSPLT` is ignored, and QEMU's `usb-hub` is a full speed one. Only `SimulatedDwc2` checks splits.
- **A channel for a device that is not there never halts.** On a board it ends with a transaction error.
- **The packet ID in `HCTSIZ` is not updated.** Work out the next toggle from the packet count.

In a simulated controller, two things that look like the driver's fault are not: the hub answers the second half of a split, also after `SET_ADDRESS` has
changed the device's address; and no frame may pass while an interrupt is already waiting.

**A system on a USB drive** needs `usb-hub` and `usb-storage` in the initrd too, besides the controller's driver.

**Evidence:** `hw/usb/hcd-dwc2.c` of QEMU v10.1.0; `Dwc2Tests`, `RaspberryPiUsbTests`.
