# A kernel list can hold an object whose last reference has gone

Established: 2026-12-22

An object that leaves a list in its own `Unreferenced` (a thread in its process's list) is still on it for a moment at
reference count 0. A walker that calls `AddReference` on it makes 0 into 1, and its `Release` frees the object twice. The
list's lock does not prevent this: the count drops outside it.

**Evidence:** #147, found by reading `Process.EndWaits` while writing `ProcessThread`; never observed.

**Apply:** a walker takes its reference with `KernelObject.TryAddReference` and skips the object when it fails.
`AddReference` is only for someone who already holds a reference.
