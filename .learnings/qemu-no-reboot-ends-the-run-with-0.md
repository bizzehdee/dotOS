# Under -no-reboot, a guest reset ends QEMU with status 0

Established: 2026-12-21

`build/run.sh` passes `-no-reboot`. A reset the guest asks for therefore ends QEMU as a clean shutdown would, with status 0,
on every architecture:
- x64: the FADT's reset register, port 0xCF9 = 6 on q35;
- arm64: PSCI `SYSTEM_RESET` through HVC on `virt` under edk2, where the device tree's `/psci` `method` is `hvc`;
- riscv64: SBI System Reset through OpenSBI.

That status is neither 33 (success) nor 35 (failure), so a test can tell a real reset from either.

**Evidence:** #58. `init-crash` and `core-loss` on all three architectures: `restarting the machine: …`, then QEMU exited
with 0.

**Apply:** expect `Qemu.ResetExitCode` (0) from a scenario that restarts the machine, and check the kernel's
`restarting the machine` line, since 0 alone would also be any clean QEMU exit.
