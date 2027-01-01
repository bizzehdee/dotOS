# Bit 63 of a badge is not free for a role

Established: 2027-01-01 (#166)

`ServiceRoles` uses bits 40 to 62. Bit 63 looks like the next one, but FileSystem marks the badges of its own sessions with it (`SessionTable.SessionBit`), so a role there is taken for a session and every call gives `PeerDied`.

A badge only means something at the endpoint that it was made for. So a role can have a bit that another subsystem uses: `Network` is one at Device and at Network, `Firmware` at Device and at FileSystem.

**Apply:** before adding a role, take a bit that means nothing at that endpoint, and say both uses in its comment.
