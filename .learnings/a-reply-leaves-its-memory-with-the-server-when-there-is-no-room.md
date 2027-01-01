# A reply leaves its memory with the server when the caller has no room for it

Established: 2027-01-01 (#254)

`Reply` gives `Ok` also when the memory object in it did not move: the caller's table was full, or its memory quota did not stretch. The server
then still holds it, and nothing tells it so. Any client at its limit could use up a server's memory and capabilities in this way, call by call.
`IpcServer.Serve` therefore closes the memory objects of each reply once the next message is there. For one that did move that is harmless: a
handle has the generation of its slot, and the slot was freed.

This only works because a move that fails leaves the sender's handle as it was. Until #254 `CapabilityTree.Move` took the capability out first and
put it back under a new handle, so that closing gave `InvalidHandle` while the count went up: the sign to look for when something cannot be closed
but is still held.

The client sees an empty slot and `Ok`. What was in the buffer is gone, so a stream must not go on as if nothing was missing: `TcpSocket` gives
`QuotaExceeded` from then on.

**Evidence:** `user-ipc-generated`, where 20 replies without room left the server with 20 memory objects more.

**Apply:** a server with a receive loop of its own closes them too. A service must not count on having the memory that it replied with.
See a-call-can-succeed-without-its-capability.md and a-failed-call-leaves-its-memory-with-the-sender.md.
