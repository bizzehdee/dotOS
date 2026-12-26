# A failed `TryAcquire` has given the interrupts back

Established: 2026-12-26

`SpinLock.TryAcquire` masks interrupts, and restores them when it does not get the lock. Code in a loop around it runs with whatever the
caller had, so it can be preempted, and go on on another CPU. Anything there that takes something from this CPU (`CpuLocal`, a pending
IPI) and acts on it afterwards must mask interrupts itself.

**Evidence:** #162. `TlbShootdown.Broadcast` took a request in such a loop and served it a moment later. In 1 of 76 boots a thread was
preempted between the two, and all four CPUs spun for good. A comment said that interrupts were masked there. A stress test with more
threads than CPUs, half of them masked, hung on x64 at once.

**Apply:** when all CPUs spin, run QEMU with `-gdb unix:<path>,server=on,wait=off` and take `thread apply all bt` before ending it: the
stacks showed the lock and who waited for what.
