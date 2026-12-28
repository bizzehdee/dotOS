# SCSI says once only that a medium was changed

Established: 2026-12-28

A unit reports a changed medium by failing the next command with sense 6/28h, and clears it with that answer. If the answer, or the REQUEST SENSE after it, is lost
on the bus and the command is simply tried again, a write meant for the old card goes to the new one. So for a removable unit:
- After a command whose status was lost, ask for the sense before anything is tried again.
- When the sense is lost too, take the medium to be another.

**Evidence:** `StorageDriverTests.NothingMeantForOneCardReachesTheNext` (#84), which fails without either.

QEMU: `qemu-xhci` has ports 1 to 4 for `device_add`, each for both speeds; the 8 ports of the log are the controller's. For a slower `usb-storage`, put it behind
`usb-hub`, which is full-speed only.
