# What a host test serves stays in memory until it is stopped

Established: 2026-12-26

`HostIpc.Serve` and the host's `PageBuffer` keep their objects in static tables. A fake device that is served and never stopped stays
there for the whole test run, with everything it refers to. A test that makes a new fake disk for each of its rounds then grows without
limit, and still passes.

**Evidence:** #76. The FAT32 tests made some 2,500 simulated volumes of 1 to 64 MiB and reached 9.2 GB; seven copies at once used up a
30 GB machine. With each volume stopped and its buffers closed, the same tests need 0.27 GB.

**Apply:** a fake that is made in a loop is `IDisposable` and calls `HostIpc.Stop`. Measure a new test's peak (`/usr/bin/time -f %M`)
before running it beside others.
