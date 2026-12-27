# Exit 33 does not mean that a scenario passed

Established: 2026-12-27

The kernel ends QEMU with 33 when it got to the end of a test boot, also when Init exited with 1 because a test program had failed. The integration tests
look for each line they expect besides. A script that repeats a scenario has to do that too: at least `init exited with status 0`, and the last line of
what it repeats. Look at one log in full before believing a row of passes.

What it cost: 54 repeats of the `volumes` scenario counted as clean. All of them had stopped at the first check, because a disk image made by hand was
wrong.

**Evidence:** #171.
