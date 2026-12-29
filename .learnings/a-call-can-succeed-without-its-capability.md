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

**Also seen:** 2026-12-29, #181. Here it was the server's memory. `usb-net` had 62 KB of its 8 MiB left when Network handed it a batch of
64 KiB, and 2 MB more after a collection. Garbage counts against the quota, and a heap collects only when it is due (every 4 MiB) or when
its own allocation is refused, never for a message that arrives. The server saw handle 0, answered `InvalidHandle`, and the client took
that for a server that is gone.

**Apply:** a server that takes buffers needs room for all that its clients may have with it, for what it uses itself, and for 4 MiB of
garbage; measure the least of `CurrentProcess.MemoryLeft` under load. For a buffer that did not come it answers `QuotaExceeded`, not `InvalidHandle`.
Also, close what a poll opened before it polls again. When a call gives `InvalidHandle`, find out first which side gave it, and
look at the caller's capabilities (`CurrentProcess.CapabilitiesHeld`) before the server's.
