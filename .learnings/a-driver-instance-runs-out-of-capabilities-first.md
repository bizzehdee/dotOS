# A driver instance runs out of capabilities before memory or threads

Established: 2026-12-21

A driver instance's capability quota fills faster than its memory or threads. Each device costs:
- its endpoint and the copy it publishes;
- an MSI's handler and notification;
- a page-heap run for each thread stack;
- the thread handles;
- its MMIO, configuration and grant capabilities;
- since #60, its Log writer and Config section.

Copies Device gives a driver that are not node resources (the grant it only looks at, the subsystems it feeds, the Log writer and Config section) are never revoked by Device. So they stay in the driver's table after the device goes, unless the SDK closes them (`DeviceContext.CloseAll` after `RemoveDevice`).

Failures are quiet. `Thread.Start` returns null when its stack's page-heap run cannot get a capability, and a driver that ignores that leaves its device's endpoint with no server, so every call to it waits forever.

**Evidence:** #60. The devices test hung on the third report of edu: its `Factorial` call never returned, and edu-driver's serving thread had not started. After closing the leaked copies, `Publish` failed with `QuotaExceeded` at 32 capabilities. With 64, the scenario passed on all three architectures.

**Apply:**
- Check `Thread.Start` for null in drivers.
- Close what a device's context held when it goes.
- When a driver's call never returns, look at the instance's capability quota (`DriverCapabilities` in Device) before the IPC path.
