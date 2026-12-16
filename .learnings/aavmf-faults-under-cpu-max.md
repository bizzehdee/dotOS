# Ubuntu's arm64 UEFI firmware faults under QEMU 10.2's `-cpu max`

Established: 2026-12-16

With `qemu-efi-aarch64` 2025.11-3ubuntu7.4 (`AAVMF_CODE.no-secboot.fd`) and QEMU 10.2.1,
`-machine virt -cpu max` prints the firmware banner and then hangs, before Limine runs. The CPU sits
at PC 0x5200 with `ESR_EL1 = 0x86000006`: an instruction abort at the same exception level, a
level-2 translation fault, on the firmware's own exception vector (`VBAR_EL1 = 0x5000`). Every
exception faults again on the same address. Turning off `pauth` (`pauth-impdef=on`), SVE, SME or
LPA2 does not help. `cortex-a72`, `cortex-a76` and `neoverse-n2` all boot the full chain.

**Evidence:** QEMU monitor `info registers` sampled every 4 s, and gdb reading `ESR_EL1`,
`ELR_EL1`, `FAR_EL1` and `VBAR_EL1`, on 2026-12-16.

**Apply:** `build/run.sh` uses `-cpu cortex-a72` on arm64 (the ARMv8.0-A core matching ILC's
`armv8-a` baseline; user's choice on 2026-12-16). A hang right after the arm64 firmware banner
is this, not the kernel. Retest `-cpu max` after a firmware or QEMU upgrade if a newer core is wanted.
