# Numbers that a service gave out mean nothing to the next one

Established: 2026-12-26

A subsystem that restarts on the same endpoint answers its clients as if nothing had happened, but has none of their nodes or sessions.
If it counts from 1 again, an old number may even be another client's or another thing's. A client that keeps such a number, and whose
own side does not change at the restart, waits for ever.

**Evidence:** #161. The initrd's volume stays in Storage when Device restarts, and FileSystem waited for the old Device's node. Its test
passed for a day, because on a fast machine it was done before the old driver had ended. When FileSystem reported the volume again at
once, the new Device had no driver packages yet, and that had to be handled as well.

#164: after a restart of Device, Storage and FileSystem each find out by looking every 5 s. When FileSystem was first, it mounted volumes on
Storage's old disks. Storage's cache answered every read, so the volumes looked well, and the first write failed.

**Apply:** a service that passes on what another gave it asks that one first whether it is still there; an answer from a cache proves nothing.
Number things so that no two instances agree, and let a client ask whether its number still means something. In a test of a
restart, compare with the time of the kill, so that what is left of the old instance cannot pass.
