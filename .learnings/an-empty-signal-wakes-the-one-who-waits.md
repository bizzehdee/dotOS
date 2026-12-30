# A signal without bits wakes the one who waits

Established: 2026-12-30 (#213, #216)

`Notification.Signal(0)` tells whether anybody can still wait for it: `PeerDied` when nobody can. Display and Network use that to see whether an app has
ended. But the kernel takes a waiter off the queue for any signal, so an empty one wakes it too, with no bits.

**Evidence:** Console looked at a session that way at each key. At Enter that woke the shell, which found the line before Console had echoed the Enter, and
answered first: `time2026-12-30 …` on one line. It failed 13 of 19 tests of a full run and passed in the narrower run before, as it depends on timing.

**Apply:**
- Do not use it where the waiter reads something that is made afterwards. Send the real signal and look at its status instead.
- Whoever waits must be ready for a wait that ends without bits.
