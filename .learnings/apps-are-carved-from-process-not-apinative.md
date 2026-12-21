# An app's quota is carved from Process's pool, not ApiNative's

Established: 2026-12-21

`ProcessCreate` charges its caller, and the caller is the Process subsystem, which runs the loader for every start. So
every program started through Process (ApiNative's apps, Device's drivers, the subsystems) takes its quota from Process's
pool. The quota ApiNative or Device asks for is only the size. The loader's shortfall message describes the pool of "this
process", which is Process's.

**Evidence:** #60. With Log and Config added at 16 MiB each, `crash-app-plain` could not start: "this process has 14 MiB
left". ApiNative's own quota, measured with `QuotaGet`, still had its whole 32 MiB limit and 3.3 MiB used.

**Apply:** when a start fails with `QuotaExceeded`, look at Process's pool (Init's `ProcessMemoryBytes`, now 320 MiB).
Size every new service's quota with that pool in mind.
