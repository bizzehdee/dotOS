# A chained Limine reads the limine.conf beside it, and needs no hash under Secure Boot

Established: 2027-01-01 (#166), with Limine 12.11.3 in QEMU on x64, arm64 (both also with Secure Boot) and riscv64

An entry `protocol: efi` with `path: boot():/EFI/PREVIOUS/BOOTX64.EFI` starts a second Limine, which looks for `limine.conf` in its own directory before `/EFI/BOOT`. Its enrolled hash is checked against that file, so each directory is sealed on its own.

Limine otherwise stops at a path without a hash once its configuration is enrolled. For this protocol it does not: the firmware checks the signature of what it loads (`chainload.c`, linked in `research/index.md`).

In tests:
- The menu reads the serial line with `serial: yes`. A digit starts that entry. An arrow key is several bytes, which did not arrive as one.
- The menu prints no line end, so `ExternalProcess.OutputSoFar`, which has whole lines only, does not show it until the kernel runs. Press the key every second until then.
- The kernel's log says which file it is from: `kernel file: /EFI/dotOS/<version>/<architecture>/kernel.elf`.

**Apply:** when changing `build/limine.conf.in`, the seal, or what the boot menu offers.
