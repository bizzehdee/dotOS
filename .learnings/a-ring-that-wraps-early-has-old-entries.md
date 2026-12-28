# A ring that wraps early has old entries left in it

Established: 2026-12-28

xHCI's rings say with a cycle bit whether an entry is new, and the bit flips on each turn. An entry that is skipped, because the next group did not fit
before the end, keeps the bit of the turn before. Two turns later that bit is the current one, and the controller takes the old entry for a new one.
Write the current bit into everything that is skipped (`ProducerRing.Begin`).

Related: a halt can come to light while the command that stops the endpoint is under way. Look at the state again after `Stop Endpoint`, and give
`Reset Endpoint` when it has halted meanwhile (`UsbDevices.Recover`).

**Evidence:** #82, `XhciTests.ARingLeadsBackToItsStart`, `UsbTransferTests.ANewDriverStartsAnew`; xHCI 1.2c §4.9.2, §4.6.8.
