# Count and ask the same CPUs

Established: 2026-12-31 (#236)

A CPU can be turned off and on at any time (#101), so two looks at "which CPUs are there" can differ. `TlbShootdown.Broadcast` counted the CPUs and then looked again to ask them. One that came back in between answered without having been counted, the count went to -1, and the wait for 0 never ended.

- It showed only when the host's CPUs were all busy: 11 of 54 runs of `cpu-hot-plug` hung then, and none of 60 on an idle host.
- The registers of the CPUs suggested another cause, a CPU that never gets the lock. The memory of the statics settled it: over QMP, `x /12wx <address>` a few times, with the address of `__NONGCSTATICS…TlbShootdown` from `nm out/x64/kernel.elf`.
- A CPU is there before its interrupt controller is. What it is sent in between is in `PendingIpis`, and no interrupt comes for it.

**Apply:** take one snapshot of the CPUs and use it for everything. Try a race with more busy processes than the host has CPUs. For a hang, read the counters before choosing a cause.
