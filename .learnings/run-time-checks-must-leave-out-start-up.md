# A check on a process's run time must leave its start-up out

Established: 2026-12-22

A process starts up in its own time, and QEMU counts the time the host took a virtual CPU away as that process's run time. So
its start-up grows with the host's load, while the work a test means to measure stays about as long.

**Evidence:** #139. `user-lend` failed 7 of 20 runs with ten guests at once and 24 spinning host processes. The servers spent
12 to 66 ms starting, and at most 22 ms after the tenth call. Read from the tenth call on, all 20 runs were within the limit.

**Apply:** read a group's run time once the work is flowing and again at the end, and check the difference. To reproduce a
failure seen only in the full suite, run the scenario ten at a time beside busy loops on most of the host's CPUs.
