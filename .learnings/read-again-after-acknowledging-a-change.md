# Read a port again after acknowledging its change

Established: 2026-12-28

A change bit says that something happened, not how often. A driver that reads a port, acknowledges the bits it saw and acts on what it read misses
whatever came in between: the second change set a bit that was set already, gave no event, and was acknowledged with the first. A device plugged in at
that moment is never found. Read the state again after the acknowledgement and act on that (`XhciController.Look`, `UsbHub.Look`).

A simulated device hides this when it announces the change again at once. A hub's status endpoint is asked only every so often.

**Evidence:** #82, `ADeviceThatComesWhileTheLastIsAcknowledgedIsFound` in `XhciTests` and `HubDriverTests`; xHCI 1.2c §4.19.2.
