# A kernel thread cannot be started before the CPU topology is known

Established: 2026-12-17

`Scheduler.Start` places the thread with `Place`, which reads the scheduling domains (`FillViews`) that
`Topology.Initialise` and `Topology.Finalise` build. Starting a thread straight after `Scheduler.Initialise`
faults on a null domain.

**Evidence:** starting the process reaper (#115) right after `Scheduler.Initialise` in `KernelMain`, 2026-12-17:
`#PF` reading 0x8 in kernel mode, with the faulting address inside `Scheduler.FillViews`, before any CPU report.

**Apply:** start boot-time kernel threads after `Topology.Finalise` (as `ProcessReaper.Start` is). Creating a thread
earlier is fine; starting it is not.
