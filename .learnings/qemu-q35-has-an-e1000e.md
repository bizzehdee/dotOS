# QEMU's q35 machine has an e1000e card unless told otherwise

Established: 2026-12-28

With no network option on the command line every x64 guest gets an Intel 82574 with QEMU's user network. So the `e1000e` driver is loaded in all x64 tests, and `devices` shows it.

**Evidence:** the log of `DriverTests` on x64 (#87) has `published e1000e.0` with no network option on the command line.
