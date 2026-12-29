# Closing a capability leaves the copies made from it

Established: 2026-12-29 (#184)

`CapClose` moves the children of a capability up to its parent; only `CapRevoke` removes them. So a service that was given a copy of a client's
notification still has a valid handle after the client closed its own, or ended. `Signal` on it succeeded, and three services that swept by that
(Network's sessions and app sessions, Config's watchers) never swept anything. Nothing failed: ports stayed open and tables filled up.

- `NotifySignal` gives `PeerDied` now once no capability with `Wait` is left. To ask without signalling anything: `Signal(0)`.
- An endpoint says so by itself (`PeerDied` without a receiver, #40).
- For memory, registers and everything else nothing says so: revoke, or have somebody tell.
- **Why no test saw it:** the host test handed over the very handle that it closed later. A test of "the other side is gone" has to give a copy
  (`ForSignalling`), as the system does. The host double counts waiters as the kernel does since then.
