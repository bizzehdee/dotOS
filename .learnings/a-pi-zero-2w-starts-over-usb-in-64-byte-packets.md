# A Raspberry Pi Zero 2 W starts over USB, but its start.elf takes no packet over 64 bytes

Established: 2027-01-01 (#256)

With no SD card in it, the board offers itself on its USB data port (`0a5c:2764`) and takes all its files from the host: Raspberry Pi's `rpiboot -d
<directory>`, with the files of the card in that directory. No card has to be written for a new build.

`rpiboot` of 2024-09 stops half way with it: `bootcode.bin` takes large transfers, but once `start.elf` runs, every file over 64 bytes times out with 0
bytes sent. The board says "high speed" and a packet size of 64, which the USB standard does not allow there, and the host's controller sends 512. Sent as
transfers of 64 bytes each, all goes through, 25 MB in about 19 seconds. The stage before needs the large ones, so a sender has to change over after
`fixup.dat`, and back when the board starts again.

- The stray `USB disconnect` after the last file is the kernel starting, not a failure.
- `armstub8.bin` in the directory replaces the firmware's own start code, which is how a CPU can be kept from the kernel for another purpose. The kernel
  leaves the first 4 KiB alone, and the boot shim passes over a CPU whose `enable-method` is not `spin-table`.
- QEMU's `raspi3b` has 1 GiB. The board has 512 MiB, of which the firmware keeps some: 446 MiB are left. Use `-m 448M` with another machine.
- A pin that does not answer may be dead: pins can be tested from the inside with their own pull resistors and GPLEV.

**Evidence:** logs of the board on 2027-01-01; the kernel's `bulk endpoint 0x1 has invalid maxpacket 64`.

**Apply:** before asking for an SD card to be written, and when a start over USB stops at `config.txt`.
