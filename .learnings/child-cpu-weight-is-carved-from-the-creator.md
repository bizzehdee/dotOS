# A child's CPU weight is carved from its creator's

Established: 2026-12-19

`ProcessCreate`'s quota is carved from the caller's (`Quota.TryCarve`), and that includes the CPU weight. The creator
must keep at least 1 more weight than it gives (`Group.Weight >= weight + MinimumWeight`). A root process such as Init
has the kernel's 1024 (`QuotaPolicy.RootWeight`). So a child asking for 1024, "ordinary priority", always gets
`QuotaExceeded`, though its memory, threads and capabilities fit.

**Evidence:** #48. The first `init` run on x64 printed `could not start name: out of memory or quota (8)` with
`ProgramOptions.CpuWeight` at 1024. At 64 Name started.

**Apply:** give children a fraction of the creator's weight. `ProgramOptions.DefaultCpuWeight` is 64. When a
`ProcessCreate` gives `QuotaExceeded`, check the weight before the memory.
