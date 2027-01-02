# OVMF reads memory it calls free as it wakes, before it has written there

Established: 2027-01-02 (#260)

QEMU's x64 firmware puts small usable ranges between its ACPI NVS memory: `0x808000`-`0x80afff` and `0x80c000`-`0x813fff`. On the way back from S3 it walks a list at `0x810000` that it has
not started yet. What the OS left there decides what happens: a word pair such as `8, 0` looks like an entry, and the firmware then believes in almost 4 GiB of memory, puts its stack where there is none, and
resets. It only reads there, it never writes.

What it looked like: after "drivers are suspended" nothing more, and with `-no-reboot` a QEMU that ends with status 0. A boot either never wakes or always does, because the same data stays in those frames. A change
of a few bytes in any program moves what lies there, so a whole build can be free of it, or a change that has nothing to do with sleeping can seem to be the cause.

**Evidence:** zeroing `0x810000`-`0x813fff` from outside during the sleep cured 10 of 10 such boots; zeroing only the other gap frames cured 0 of 11.

**Apply:** `FrameAllocator.IsFirmwareGap` keeps such gaps out of use, and they are zeroed at boot. When a machine does not come back from a sleep:
- look first at whether the firmware got to the waking vector: `-gdb`, a hardware breakpoint on its address (`Z1`), then `info registers`. In real mode it did; in 64-bit mode something else ran into it;
- compare the firmware's memory (`pmemsave` while it sleeps) between a boot that wakes and one that does not;
- a read watchpoint set while it sleeps (`Z3`) shows what the firmware looks at.
