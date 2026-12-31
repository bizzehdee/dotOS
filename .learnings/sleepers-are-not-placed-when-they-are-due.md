# A sleeper that is due is queued where it slept

Established: 2026-12-31 (#103)

`Wake` goes through `Placement.Choose`, but a thread whose sleep or timeout ends is queued by `Scheduler.OnTimer` on the CPU whose timer it was, without asking. A rule in `Placement` alone does not reach
threads that mostly sleep: one that started away from its home node stayed away for good, 100 wakes of 100, and only when every CPU at home was busy at its start.

**Apply:** a new rule about where threads run has to be in `Placement` and in `OnTimer`, and is worth a test in which the thread starts in the wrong place.
