# A USB device that was reset answers in another's place

Established: 2026-12-28

A USB 2 device answers to address 0 from the moment its port is reset until it has an address. A second one in that state on the same bus answers the
same packets. Two ways into it are easy to miss:
- **A device that failed.** It keeps its port on. Turn the port off (`PORTSC` bit 1, or `CLEAR_FEATURE(PORT_ENABLE)` on a hub) before the next device.
- **A hub's driver that was killed** between the reset and the address. So `xhci`, not `usb-hub`, turns the port off (`UsbDevices.TurnOff`).

USB 3 devices are found by their route and have no such trouble.

What finds it: the simulated controller counts devices without an address at every `Address Device` (`SimulatedXhci`), and `HubDriverTests` stops the hub's
driver at different moments. QEMU does not show it, since it delivers by port.

**Evidence:** #82; USB 2.0 §9.1.1.
