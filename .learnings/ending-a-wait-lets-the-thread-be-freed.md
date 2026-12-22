# Ending a thread's wait lets it be freed before you wake it

Established: 2026-12-22

The usual order is: under a lock, take the thread off its queue and mark its wait over; drop the lock; wake it. Between the
last two, any other wake lets it run. If its process is being killed, the reaper's wake makes it exit, and it is freed.
Whatever then uses it, even the wake itself, uses freed memory.

**Evidence:** #145, a kernel panic in `TakeLoan` seen three times in full suite runs. Instrumented, every panic showed the
caller with 0 references and its call already abandoned. The gap was long because returning a loan just before can cost the
receiver its CPU. With one CPU that is usual; with two or four the stress scenario did not fail in 9 runs each, so more CPUs do not make a
better race test.

**Apply:** take a reference under the lock, before the wait is marked over, and finish with `Scheduler.WakeAndRelease`; or wake
under the lock the waiter must take before it leaves, as `Futex` and `ThreadControl` do. Run a race test with one CPU too.
Related: [a-list-can-hold-objects-with-no-references.md](a-list-can-hold-objects-with-no-references.md).
