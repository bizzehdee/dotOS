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

**Apply:**
- Close what you sent once it is given.
- Make anything created through a device's capability a child of it (`CapabilityTree.GrantUnder`).
- When a carve fails with `MissingRights`, look for a copy or an object made through it that is still alive.
