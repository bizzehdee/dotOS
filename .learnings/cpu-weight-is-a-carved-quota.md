# CPU weight is carved from the parent's quota, like memory and capabilities

Established: 2026-12-21

`ProcessCreate` carves a child's CPU weight from its creator's scheduling group, and the creator must keep at least 1. So
weight is a fourth pool, besides memory, threads and capabilities, and the one most easily used up. The default
`ProgramOptions.DefaultCpuWeight` is 64. Init's own weight is the kernel's root weight, 1024 (`QuotaPolicy.RootWeight`), so
nothing under Init can hold more than about 1024 in all.

**Evidence:** #55. Process (weight 640) had the subsystems and three drivers running when ps2 and uart16550 failed with
`QuotaExceeded`. The loader's message, extended to print what was left, showed 85 MiB, 134 threads and 116 capabilities free,
with weight 64 left. A child of 64 needs 65. Raising Process's capabilities to 2048 changed nothing about that failure.

**Apply:** when a process cannot be created with `QuotaExceeded`, check the creator's CPU weight first, with `QuotaGet`. Give
many small processes (drivers) a small weight, and size a starter's weight for how many children it will hold, within its
own parent's.
