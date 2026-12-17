# Equal scheduling groups get equal CPU only if every CPU carries the same load

Established: 2026-12-17

With per-CPU fair queues and a thread's effective weight `group weight × thread weight / the group's
runnable weight on every CPU`, each group's threads together carry its weight, but the CPU time a group gets
on one CPU is its weight there over that CPU's total load. Groups end up equal overall only when every CPU's
total load is the same. Two things broke that in the model:

- Balancing with a coarse threshold (25 % more load plus half a nice-0 thread) never moved anything, since
  diluted group weights are far below half a nice-0 thread: equal groups ended 5.6 % apart on 8 CPUs. Moving
  the entity lighter than the load gap that narrows it most (pull or push) brings them within 0.1 %.
- A CPU running a single thread makes no scheduling decisions (it is tickless), so its weights are never
  refreshed and it looks loaded with the weight its thread had when it started alone in its group. Balancing
  must refresh each CPU's weights, under its lock, before reading its load.

Linux's default group-share mode ("concur") grows a group's total weight with its busy threads, so it would
not give equal groups equal CPU either; the plan's "an app with 100 threads gets the same share as an app
with one" needs the "smp" formula.

**Evidence:** `SchedModelTests.TwoEqualGroupsGetEqualCpuWhateverTheirThreadCounts` on 8 CPUs: 0.556 with the
threshold, 0.528 with gap-based moves but stale weights, 0.500 with both fixes; the trace showed a CPU with
one A thread reporting load 1024 instead of 128. Linux v7.3 `kernel/sched/fair.c` (`https://github.com/torvalds/linux/blob/v7.3/kernel/sched/fair.c`).

**Apply:** read before changing load balancing, group weights, or when a fairness test drifts by a few
percent.
