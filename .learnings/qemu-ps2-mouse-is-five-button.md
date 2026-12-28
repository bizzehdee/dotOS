# QEMU's PS/2 mouse answers both IntelliMouse knocks, and OVMF uses a PCI serial port

Established: 2026-12-21

- **The mouse.** QEMU's PS/2 mouse reports id 3 after the sample-rate knock 200, 100, 80, and id 4 after 200, 200, 80. So it
  sends 4-byte packets with the wheel in the low nibble and buttons 4 and 5 in bits 4 and 5 of the fourth byte. QMP's
  `wheel-down` gives a positive wheel value.
- **The serial port.** With `-device pci-serial`, OVMF prints its boot console (escape sequences, `BdsDxe` lines) on that
  port before the OS starts. A test that reads the port's file must look for its line, not compare the whole file.
- **Pointer events.** QMP `input-send-event` relative events reach the PS/2 mouse on q35 only while no USB tablet is
  attached; `build/run.sh` adds none.

**Evidence:** #55, the `drivers` scenario's x64 run: `ps2: keyboard ready, mouse ready with id 4`, and the UART file began
with OVMF's output.

**Apply:** expect id 4 in QEMU tests of PS/2; match lines inside a serial port's file.

**It has room for four packets** (QEMU 10.2.1, `hw/input/ps2.c`). While it is full, a button that is pressed and released is never sent, and a turn of the wheel only with the next event. After many movements a test has to wait before it clicks (#180, 2026-12-28).
