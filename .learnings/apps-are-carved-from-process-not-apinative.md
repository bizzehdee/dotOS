# An app's quota is carved from Process's pool, not ApiNative's

Established: 2026-12-21

`ProcessCreate` charges its caller, and the caller is the Process subsystem, which runs the loader for every start. So
every program started through Process (ApiNative's apps, Device's drivers, the subsystems) takes its quota from Process's
pool. The quota ApiNative or Device asks for is only the size. The loader's shortfall message describes the pool of "this
process", which is Process's.

**Evidence:** #60. With Log and Config added at 16 MiB each, `crash-app-plain` could not start: "this process has 14 MiB
left". ApiNative's own quota, measured with `QuotaGet`, still had its whole 32 MiB limit and 3.3 MiB used.

**Apply:** when a start fails with `QuotaExceeded`, look at Process's pool: all of the machine's memory but
Init's share (`StartProcess` in Init). Size every new service's guarantee, threads, capabilities and CPU weight with that
pool in mind: they are taken in full when it starts.

**Changed (2027-01-01, #257):** a memory limit is a ceiling now and takes nothing from the pool; only the guarantee does.

**Again (2026-12-30, #98):** 104 MiB more for Display and a new service left 8 to 11 MiB of a machine with 1 GiB.
`virtio-net` no longer started on x64 and no app on arm64, though most of the memory was free. The services' own tests did
not notice. After raising a quota run what starts most programs at once: `RepositoryTests` and `SoftwareTests`. #215 is
about the budget as a whole.

**Threads too (2026-12-30, #213):** one more service with the default of 16 threads left 8 for apps and late drivers, with 39 MiB of memory still there.
`fat32` for a USB stick and `gui-app` no longer started. The message names all four quotas: read each of them.

**Measured (2026-12-30, #215):** most services held two to six times what they ever used, but Display on arm64 had come within 0.4 MiB of its limit, and
`virtio-console` used 7.6 of 8 MiB. So measure before a quota goes down. The kernel keeps the peaks (`QuotaGet`, `memory` in the shell), and `MemoryTests` guards
what is left. A peak depends on the collector, which lets a heap grow by 4 MiB, or by what was live, before it collects: a large array counts twice.
