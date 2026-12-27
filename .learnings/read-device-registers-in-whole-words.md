# Read device registers in whole words

Established: 2026-12-27

QEMU answers an unaligned byte read of an xHCI capability register with 0, not with the byte. The specification promises byte access only for the two
semaphores of `USBLEGSUP` (§7.1.1), so a real controller may do the same. Read a register with the width its specification gives and shift the field
out. Have a simulated device refuse any other width, as `SimulatedXhci.Reading` does.

What it cost: the driver read the pointer to the next capability, byte 1 of each, by itself. The list ended after its first entry, and the driver found
4 ports of 8 without any error. The simulated controller answered byte reads, so every host test passed.

**Evidence:** #81, QEMU 10.2.1.
