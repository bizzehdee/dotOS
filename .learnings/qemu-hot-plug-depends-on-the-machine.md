# QEMU plugs PCI cards in differently on each machine

Established: 2026-12-24

- **q35 (x64)** uses the firmware's hot-plug: a platform event runs `_GPE._E01`, which notifies the slot's device. It shows in
  `_OSC`: the firmware does not hand over native hot-plug.
- **`virt` on arm64** hands native PCIe hot-plug over in `_OSC` and has no hot-plug methods. Plugging a card in there was not tried.
- `pcie.0` takes no card at run time. The machine needs `-device pcie-root-port,id=rp0,chassis=1,slot=1`, and the card
  goes on `bus=rp0`.
- `device_del` only asks. It answers at once, and the card leaves when the guest has run `_EJ0`; look for it with `qom-list` on
  `/machine/peripheral`.
- The new card has no addresses: OVMF gave the empty port 2 MiB of memory and 512 MiB of prefetchable memory, and the system must
  place it there.

**Evidence:** #66, the tables and runs of QEMU 10.2.1.

**Apply:** test the firmware's hot-plug on x64 only, and native hot-plug (M11) on another machine.
