# QEMU's keyboard and mouse refuse to clear a halt

Established: 2026-12-28

QEMU 10.2.1 answers `CLEAR_FEATURE(ENDPOINT_HALT)` with a stall for `usb-kbd` and `usb-mouse`; its hub and its storage accept it. The request is also
wrong for an endpoint that works: when a device refuses it, the controller counts packets from the start and the device does not. So:
- Stop and empty an endpoint for a new driver (`Stop Endpoint`, `Set TR Dequeue Pointer`), which keeps the count. Clear only one that has halted.
- Do not take the refusal for a broken device. If the endpoint is still halted, the next transfer says so.

How to see it: `-trace 'usb_xhci_xfer_*' -trace 'usb_xhci_ep_*' -D <file>`; `ret -3` is a stall.

**Evidence:** #177, `UsbHidTests` after `drv kill usb-hid`; `HidDriverTests` with `RefusesClear`.
