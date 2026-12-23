# When an object names its own lock, renaming it needs the old lock

Established: 2026-12-23

A scheduling entity's `Cpu` says which CPU's lock guards it. Readers take the lock it names and check the name again. That
check protects them only if nobody can change the name without holding the lock they took. Holding the *new* CPU's lock is
not enough: the two sides then hold different locks and both believe they own the entity.

**Evidence:** #157. A server queued an entity on its own CPU, under its own lock, while the entity still named the caller's
CPU. A kill recalled it under the caller's CPU's lock at the same moment, and the entity ended in two run queues.

**One corrupted run queue looks like many bugs.** The same fault showed as a hang with every CPU idle, an endless loop in
the queue, "an exited thread was resumed", and "kernel stack overflow". The last was a fault on a stack already freed: each
trap frame faults in turn until one lands in the guard. A fault address *inside* the stack, not in the guard, tells the two
apart.

**Finding it:** 11,000 rounds on idle host CPUs showed nothing. Nine 4-CPU guests on 12 host CPUs (`taskset -c 0-11`) failed
within a minute, since the host then stops virtual CPUs inside short windows. A ring of scheduler events, read from the hung
guests through QEMU's gdbstub, showed the order. For the regression test, stop the code inside the window instead.

**Apply:** change the name under the old lock, or while the object cannot be found, and name the new CPU before publishing it.
Related: [ending-a-wait-lets-the-thread-be-freed.md](ending-a-wait-lets-the-thread-be-freed.md).
