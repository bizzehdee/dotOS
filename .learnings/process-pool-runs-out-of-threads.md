# Process's pool also runs out of threads, and the driver that loses is whichever starts last

Established: 2026-12-22

Every program started through Process takes its whole thread quota from Process's pool when it starts, not as it makes
threads. The default is 16, ApiNative takes 64 and a driver 8, so 256 was used up by the subsystems, one app and about eight
drivers. Which driver fails depends on the order Device finds devices, so adding a subsystem can stop an unrelated driver.

**Evidence:** #61. With the Debug subsystem and `debug-app` running, `virtio-console` got `QuotaExceeded`: "this process has
67 MiB, 0 threads, 335 capabilities and CPU weight 192 left". Raising `ProcessThreads` to 512 fixed it.

**Apply:** when a driver does not start, read the loader's whole shortfall line; the resource at 0 is the cause. After
adding a program, check what the pool has left. See apps-are-carved-from-process-not-apinative.md.
