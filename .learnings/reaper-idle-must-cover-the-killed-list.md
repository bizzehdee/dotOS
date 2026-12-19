# The reaper is not idle until its killed list is empty

Established: 2026-12-19

`ProcessReaper.Kill` keeps a reference on a killed process until a later pass finds its last thread gone and releases
it (`EndKilledWaits`). That pass takes the whole list off at its start, while `s_busy` is already false. A waiter that
checks only the dead-process and dead-thread queues can count free frames before that release. The release frees the
process, its capability table, its quota and its address-space object, which can empty slab pages that then go back to
physical memory.

**Evidence:** #122. With a 50 ms sleep put just before that release, `user-kill-suspended`'s per-round free-frame count
alternated between 258,490 and 258,494 on x64, and by the same 4 frames on riscv64. With `WaitIdle` also waiting for
the killed list and an in-progress pass, every round gave 258,494 (x64) and 257,945 (riscv64), delay or not. The
original failure was one run on loaded riscv64.

**Apply:** a "wait until the reaper is idle" must cover every list that holds a reference, and any pass that has taken a
list but not yet finished with it. To find a narrow window like this one, widen the suspect window with a delay and
see whether the counts change, before fixing it.
