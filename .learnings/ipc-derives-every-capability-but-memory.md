# IPC gives the receiver a derived copy of every capability but a memory object

Established: 2026-12-21

A capability sent over IPC is moved only when it is a memory object. Every other kind is derived: the receiver gets a child,
and the sender keeps its own. So handing a carved resource (MMIO, a grant, an IRQ line) to Device does not give up the
carving. When Device later revokes and closes its copy, the sender's still holds the hardware, and carving the same range
or requester id again is refused (`MissingRights` from `HardwareCreate`, which means "taken").

Revoking a capability removes its descendants only. An object made *through* a capability, rather than derived from it, is
a new root unless it is placed under it. Until #57 that included the DMA memory and the MSIs a `DeviceGrant` makes, and an
MSI kept its grant, and so its requester id, alive after Device revoked the grant.

**Evidence:** #57. device-tests re-reported edu after removing it. First its own copy of the configuration window's carving
blocked the window. Then, after it closed its copies, edu-driver's MSI held the grant: `resource 5 could not be carved (7)`.

The same mistake with an endpoint hides its owner's death (#141). Device duplicated a Receive capability, sent it to a new
driver and kept its own. When the driver died a receiver was still possible, so the endpoint stayed open, and a call queued on
it at that moment waited for ever. It showed in about 1 of 10 runs in which a driver faulted.

A leak of this kind is also a limit on how often something can happen (#152). ApiNative kept 5 capabilities or more per app
start, so with its quota of 256 it refused every app after the 44th, with `QuotaExceeded`.

**Apply:**
- Close what you sent once it is given.
- For anything that starts, restarts or serves repeatedly, test that `CurrentProcess.CapabilitiesHeld` comes back to what it was,
  or repeat it more often than the quota would allow if each round leaked one.
- When a call to a dead process hangs instead of failing with `PeerDied`, look for another Receive capability to its endpoint,
  first of all in the process that made it.
- Make anything created through a device's capability a child of it (`CapabilityTree.GrantUnder`).
- When a carve fails with `MissingRights`, look for a copy or an object made through it that is still alive.
