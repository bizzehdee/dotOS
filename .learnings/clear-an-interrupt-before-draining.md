# Clear a UART's receive interrupt before draining it, never after

Established: 2026-12-22

A byte that arrives after the last read and before the clear loses its interrupt. QEMU's PL011 raises the receive interrupt
only when the FIFO goes from empty to one byte, so that byte stays and the port never interrupts again.

**Evidence:** #151. `Pl011Console.TryRead` wrote ICR once the FIFO was empty. Pasting 408 bytes at a time into the arm64
shell stopped it for good after 1 and 7 pastes, in 2 of 2 runs; single commands never showed it. The code had passed its
interrupt test since M2.

**Apply:** read the FIFO until empty, which clears the PL011's receive interrupts by itself; clear only before enabling. Test
a receive path with bursts longer than the FIFO.
