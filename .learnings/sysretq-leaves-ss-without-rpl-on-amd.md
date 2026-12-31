# On AMD, sysretq leaves SS without its privilege bits

Established: 2026-12-31 (#238)

`sysretq` loads SS with `STAR[63:48] + 8`. Intel's CPUs OR 3 into it (SDM vol. 2, SYSRET), and QEMU's emulator does too. AMD's do not (APM vol. 3, SYSRET: the RPL is not forced). With 0x10 in `STAR`, a
program had SS 0x18 after its first system call. Nothing noticed until an interrupt saved it and `iretq` refused it (#GP, error code 0x18), in the trap exit, after `swapgs`: the handler then had GS 0
and faulted until the stack was full. The report said "kernel stack overflow".

**Evidence:** the halted guest's stack under `-accel kvm -cpu host` on a Ryzen 9 5950X; with 0x13 it boots. This was in every x64 build since M6, unseen for lack of a real CPU.

**Apply:**
- Test what touches x64 traps, page tables, CPU features or timing on a real CPU as well: `build/run.sh --arch x64 -- -accel kvm -cpu host`. `HostCpuTests` does for the whole system.
- "Kernel stack overflow" with a trap frame at the very bottom of the stack: look at the outermost frame on that stack, not at the last one. QMP's `x /2048gx <stack base>` reads it after the halt.
- Where the two vendors' manuals differ, QEMU's emulator does as Intel's.
