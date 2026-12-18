# A thread's quota refund arrives after it exits

Established: 2026-12-18

A process's charge for a thread (1,024 + 256 bytes, its kernel stack and guard page) comes back only
when the kernel's `ProcessReaper` frees the thread, which happens some time after the thread has
exited and been joined in user mode. A test that reads `QuotaGet`'s `MemoryUsed` right after joining
threads can therefore see more charged than at the start. One that took its baseline right after
joining earlier threads can see less: on riscv64 under TCG that happened in two of five runs,
exactly four threads' worth (0x15400 bytes).

**Evidence:** `kernel-tests runtime`'s join check on 2026-12-18, with the two readings printed.

**Apply:** compare charges only once they have settled: read, sleep, read again until two readings
agree (`RuntimeTests.SettledMemoryUsed`). Free-frame counts taken by the kernel after
`UserProgram.Wait` do not have this problem, because that waits for the reaper to go idle.
