# QEMU plugs PCI cards in differently on each machine

Established: 2026-12-24

- **q35 (x64)** uses the firmware's hot-plug: a platform event runs `_GPE._E01`, which notifies the slot's device. It shows in
  `_OSC`: the firmware does not hand over native hot-plug. With `-global ICH9-LPC.acpi-pci-hotplug-with-bridge-support=off` it
  hands it over, and the root ports work natively.
- **`virt` on arm64 and riscv64** has native hot-plug.
- `pcie.0` takes no card at run time. The machine needs `-device pcie-root-port,id=rp0,chassis=1,slot=1`, and the card
  goes on `bus=rp0`.
- `device_del` only asks: through the firmware, or natively by pressing the slot's button. It answers at once, and the card leaves
  when the guest has run `_EJ0`, or has turned the slot's power and its indicator off; look for it with `qom-list` on
  `/machine/peripheral`.
- **A card pulled out by surprise:** turn the slot's power and indicator off behind the guest's back, through the GDB server
  (`Qqemu.PhyMemMode:1`, then a write to the root port's configuration space, which `info mtree -f` locates). `PhysicalMemory` in the
  integration tests does it. This works only where the slots are native.
- **The same where the firmware has the slots (q35):** QEMU ignores the slot's power there. Use the registers of the firmware's own
  methods, 32 bits each: the bus's number (`qom-get` of `acpi-pcihp-bsel` on `/machine/peripheral/<port>/<port>`) to I/O port 0xCD0, then
  a bit for each device to 0xCC8. The monitor's `o /w` writes them. The card leaves at once and the guest hears nothing of it, until
  the next card comes.
- **Not hot-pluggable at all:** SATA disks and `nvme-ns` ("does not support hotplugging"); an `nvme` with a `drive` is.
- **An unplugged `nvme` keeps its block device** and the lock on its file. Plugging it in again needs a new node with `locking=off`.
- The new card has no addresses: OVMF gave the empty port 2 MiB of memory and 512 MiB of prefetchable memory, and the system must
  place it there.

**Evidence:** #66, #72 and #159, the tables and runs of QEMU 10.2.1.

**Apply:** test each way of hot-plug on the machine that has it, and never take `device_del`'s answer for the removal.
