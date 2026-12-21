# Under UEFI, arm64's PL031 device-tree node is disabled, and riscv64's firmware clock is fake

Established: 2026-12-21

edk2 on QEMU's arm64 `virt` keeps the PL031 real-time clock for its runtime `GetTime` service. It sets the node's `status`
to `disabled` in the device tree it passes on, and does the same to the CFI flash. The memory map marks the PL031's page
reserved. A dt-platform that skips disabled nodes therefore never reports it, and no PL031 driver binds.

**Evidence:** #55. dt-platform, made to log what it skips, printed `skipped /pl031@9010000 (dt:arm,pl031), which the
firmware disabled` with `-machine virt,gic-version=3,acpi=off`.

**Apply:** on arm64 under UEFI, get wall-clock time from Limine's date at boot (the `boot-clock` driver), not the PL031. Do
not drive a node the firmware disabled: it claims the device for itself.

**riscv64 (#142).** edk2 on QEMU's riscv64 `virt` has no real-time clock: its `GetTime` reports the same date on every
boot (2026-10-08 12:58:19 UTC in December 2026's builds), so Limine's date at boot is stale there. Treat the boot date as a
seed that a real clock replaces (`ITime.SeedUtc`), never as a clock.
