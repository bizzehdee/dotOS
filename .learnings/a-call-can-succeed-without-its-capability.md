# A call can succeed without the capability it was to bring

Established: 2026-12-24

When the receiver of a message has no room for a capability in it, or cannot pay for a memory object, the message still arrives and
the capability's slot is 0. A memory object then stays with its sender. So:
- a client whose table is full gets `Ok` and an invalid handle, and the next call through it gives `InvalidHandle`;
- a server that cannot pay for a client's buffer sees handle 0, and the client still owns the buffer.

The error names neither the quota nor the call that used it up. It looks like a fault in the server.

**Evidence:** #70. `StorageChecks` looked for disks every 20 ms and kept the sessions of those it had found. Its own table filled up,
and its reads of some disks then failed with `QuotaExceeded` once and `InvalidHandle` ever after. The drivers had never seen those
requests. Raising the drivers' memory quota changed nothing.

**Apply:** close what a poll opened before it polls again. When a call gives `InvalidHandle`, find out first which side gave it, and
look at the caller's capabilities (`CurrentProcess.CapabilitiesHeld`) before the server's.
