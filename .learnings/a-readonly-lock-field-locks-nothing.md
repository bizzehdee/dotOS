# A lock in a readonly field locks nothing

Established: 2026-12-30 (#220)

`DotOS.User.Runtime.Lock` and the kernel's `SpinLock` are structs. On a `readonly` field C# calls `Enter` and `Exit` on a
copy, without a warning. Six subsystem classes had such a field and ran unlocked from the day they were written.

The host tests can't see it: there `Lock` is `System.Threading.Lock`, a class. That one is re-entrant as well, and ours
isn't, so a method that enters twice passes on the host and hangs in the guest.

**Apply:** DK0008 rejects the field. When a class with a lock is tested only on the host, read it for nested `Enter` calls.
