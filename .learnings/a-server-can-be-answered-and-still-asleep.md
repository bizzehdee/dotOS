# A server can have its answer and still be asleep

Established: 2026-12-27

A server that answers a call on its caller's scheduling entity does not wake the caller: giving the entity back does that a moment later. In between,
the caller has its answer (`IpcWaiting` is `None`, status Ok) and is blocked, with no entity. Whoever takes the entity out of the chain at that moment, as the
recall for a killed client does, has to run that caller too, since nothing else will.

What it looked like: one subsystem's thread stopped for good after another process was killed, holding a user-space lock, so that whatever took the
lock next stopped as well. No error, no log line, about once in 150 kills under load.

**Evidence:** #170. The scenario `user-kill-chain` holds a server in that moment (`Scheduler.ReplyPause`) and fails at the first or second kill without the fix.

**Apply:** when a thread's wait can end in two steps, every path that can replace the second step must do what it does. To find such a hang:
- repeat it with `-gdb tcp:127.0.0.1:N` and have the guest sleep instead of ending when it is stuck;
- walk `Process._threads` with gdb's Python and look for a blocked thread that waits for nothing (no futex, `IpcWaiting` 0);
- a tracked pause between the two steps then makes it happen every time.
