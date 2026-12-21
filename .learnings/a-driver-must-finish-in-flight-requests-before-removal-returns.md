# A driver must stop touching a device before RemoveDevice returns

Established: 2026-12-21

Device revokes the device's capabilities as soon as `RemoveDevice` returns (#57: tell, then revoke). A request the driver
received just before its endpoint was shut may still be using the registers on another thread. When the MMIO mapping goes
underneath it, that thread page-faults and the whole driver instance ends, taking its other devices with it.

**Evidence:** #57. On x64 and riscv64 under four CPUs, edu-driver faulted right after each removal. The fault was a read of
BAR0 + 0x08, edu's factorial register, with `rbx` = 3 (device-tests' `Factorial(3)`) and `r13` = 999 (the poll loop's
count). It did not happen on a single slow run, so it is timing-dependent.

**Apply:** hold a per-device lock while a request touches the device, take it in `RemoveDevice` to wait out the request in
flight, mark the device removed, and have later requests return `DeviceRemoved` without touching it.
