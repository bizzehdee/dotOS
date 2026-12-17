# The balancer moves threads only when that narrows a load gap; a test that needs migration must force it

Established: 2026-12-17

With more CPU-bound threads than CPUs, the per-CPU loads settle at counts such as 2-2-2-1, and moving any
one thread would not narrow the gap, so the balancer (`Placement.FindImbalance`) leaves them where they are.
Busy kernel threads that sleep in bursts made migration likelier but not certain: `user-threads` still saw
no user thread change CPU in about one run in seven.

**Evidence:** `user-threads` on 2026-12-17: 9 of 9 runs failed a "some thread moved" check with seven
threads on four CPUs, 3 of 15 with bursty load and eight user threads.

**Apply:** where a test needs a thread to run on another CPU, move it with `Scheduler.SetAffinity` (which,
since #29, moves a running or queued thread) instead of relying on load.
