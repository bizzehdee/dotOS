# x64: the I/O APIC drops an edge that arrives while its input is masked

Established: 2026-12-22

Mask an edge-triggered line on x64, and an interrupt that arrives before the unmask is gone; the GIC and the APLIC keep it
pending. Devices that raise an edge only when they go from empty to not empty (the i8042's output buffer, a UART) then never
interrupt again. "Mask, signal the driver, unmask on acknowledge" is right for level-triggered lines only.

**Evidence:** #155. Keyboard and mouse stopped in 1 of 24 runs of the x64 `drivers` test, whose guest gets a few bytes of
input. With 2,000 mouse movements they stopped in 12 of 12, and in 0 of 12 with edge-triggered lines left enabled.

**Apply:** `IrqHandler` masks a line only when it is level-triggered. A rare input or serial failure in the suite is worth a
burst of input before it is called flaky.
