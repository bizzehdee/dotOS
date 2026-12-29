# QEMU's e1000e counts a frame's padding into the TCP checksum

Established: 2026-12-29

When a driver asks QEMU's `e1000e` to insert a checksum (`TXSM` in the data descriptor), the card does not add to the sum of the
pseudo-header that the driver left in the place. It works the pseudo-header out again, with the length of the frame as it was handed over.
If the driver padded the frame to 60 bytes, the length is too large and the checksum wrong by as much.

**Evidence:** #182. In the recorded frames of a card all 12 short segments had a wrong checksum, and each was right with the padding
counted into the length. All 720 long ones were right. The other side dropped the bare acknowledgments and repeated its data for ever.

**Apply:** fill in the checksum of short frames in the driver, or leave the padding to the card. When a connection stalls with both sides
repeating themselves, check the checksums in the recorded frames (`filter-dump`) before looking at TCP.
