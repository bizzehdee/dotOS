# A futex wake must not touch its waiters after dropping the lock

Established: 2026-12-18

Once `Futex.Wake` has marked a waiter unqueued and let go of the futex lock, that waiter may already be running: its timeout
passed (`BlockUntil`), or a suspension or resume woke it. It sees that it was woken, returns, and can wait again at once (a
lock's retry loop does), re-linking itself at the head of the global list through the same `FutexNext` field. A waker that
chained its chosen waiters through `FutexNext` and walked the chain after dropping the lock then followed that field into
the global list. It woke threads it never chose, missed the rest of its own, and cut queued waiters off the list by setting
`FutexNext = null`. The cut-off waiters blocked for ever (#119).

**Evidence:** `user-gc-stress` hung in about one run in six on x64. A thread dump 20 s after the stop showed the last two
threads blocked in `FutexWait` with no suspension held. With the wakes done under the lock, 8 of 8 runs passed.

**Apply:** wake a waiter while still holding the lock that made it eligible to leave, with a non-switching wake
(`WakeWithoutSwitch`), and take any requested switch after the lock is dropped. The same holds for any wait queue whose
waiter can leave on its own (timeouts, kills, suspensions): never read a link field of a thread after releasing the lock
that froze it.
