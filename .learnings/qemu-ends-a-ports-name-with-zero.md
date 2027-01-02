# A virtio console port: its name ends with a zero byte in QEMU, and comes only when asked for

Established: 2027-01-02 (#196)

- **QEMU 10.2.1 sends `VIRTIO_CONSOLE_PORT_NAME` with a zero byte after the name.** VIRTIO 1.2 §5.3.6.2 says "without a NUL terminator". Accept both.
- **The name is the answer to `PORT_READY`,** not part of the report that the port is there. A driver that only listens never learns it.
- **Nothing that the host sends arrives before the driver has sent `PORT_OPEN`.**
- **The port is known only once the device runs, and its queues have to be enabled before.** The driver starts the device, asks, resets it, and starts
  it again with the queues it needs, instead of giving memory to the queues of every port there could be.
