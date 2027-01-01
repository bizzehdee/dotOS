# A test can run a stale program without saying so

Established: 2027-01-01 (#120, #231)

The disk images in `out/` stay when a build fails, and they boot. A script that puts one new program into an image can also miss: the initrd is at `/EFI/dotOS/image/x86-64/initrd.tar` for x64
and `/EFI/dotOS/image/aarch64/initrd.tar` for arm64, and `mcopy` to any other path succeeds just as well. Either way the guest runs the program from before, and output that was added to find a
fault does not appear. That was taken for "this code is not reached", twice.

**Evidence:** #231: no line of added output for three runs, and a fault in code that had been removed.

**Apply:** look at the build's `rc=` before a run. When added output is missing, prove first that it is in the image: read the file back out of the image and compare it.
