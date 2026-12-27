# A failed call leaves the memory it was to move with the sender

Established: 2026-12-25

When a call fails because nobody serves the endpoint any more, the memory object in it never moved: the caller still owns it, though the
proxy's out parameter is empty. A client that only looks at the out parameter loses the memory, once for every try. A loop that waits for
a peer to come back then uses up the process's memory, and the error comes much later, from something else.

**Evidence:** #75. The tests' filesystem driver flushed to a volume whose Storage had been killed. Every try gave `PeerDied`, returned no
buffer and cost 32 KiB. A later mount failed for want of memory, and looked like a fault in Storage.

**Apply:** after every call that moves memory, go on with `returned.IsValid ? returned : memory`, as `DriverDisk` and `OpenedFile` do, and
close that. See a-call-can-succeed-without-its-capability.md for the case where the call gives `Ok`.

**The other way round** (2026-12-27, #80): after `Ok` the sender has it no more, so memory that two calls need is copied for each. Package sent one
driver to Device twice, and the second use failed in every guest while the host tests passed, because the stand-in for Device left the memory with
the sender. A stand-in for a callee closes the memory that it is given.
