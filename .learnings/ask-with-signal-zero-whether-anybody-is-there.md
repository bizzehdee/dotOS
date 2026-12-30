# Signal(0) asks whether anybody is still there

Established: 2026-12-30 (#213, #216); changed the same day by #218

`Notification.Signal(0)` returns `PeerDied` once nobody can wait for it any more. Display and Network use that to see that an app has ended.

Until #218 the kernel woke a waiter for it, with no bits. That made the shell answer before Console had echoed the Enter (#216), and woke every program
with a window four times a second. Now 0 changes nothing, and leaves out the badge of the capability too.

**Apply:** use it freely as a probe. To signal through a badged capability, pass at least one bit.
