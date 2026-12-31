# A driver learns of a sleep after its bus did

Established: 2026-12-31 (#109)

Drivers are resumed parents first. When `xhci` is back it hands on what its devices say at once, and that can be long before the class driver is told that the machine slept at all. A hub then
says "something was connected at port 3", its driver sees a change at a port with a device, and gives up the device that was to be kept.

**Apply:**
- A class driver must rest from `Suspend` to `Resume` (`UsbLink.Rest`), not only do something at `Resume`. `Suspend` waits until its thread does.
- First take what ended before the sleep, then forget state such as held keys. The other way round an old report presses a key that nobody releases.
- What a device was told once (idle rate, protocol, hub depth, port power) is gone. What the bus keeps by itself is the address, the configuration and the transfers.
