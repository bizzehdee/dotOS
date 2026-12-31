# QEMU's emulator does not sleep at mwait

Established: 2026-12-31 (#102)

With `-cpu max` QEMU's emulator reports MONITOR, and with more than one CPU its `mwait` only yields for a moment and goes on. A guest that idles by it keeps every host CPU busy that it has a
thread for. The hypervisor bit (CPUID leaf 1, ECX 31) is set there, so the kernel stays with `hlt` whenever it is.

QEMU has neither HWP nor CPPC, and its device trees have no `idle-states`. PSCI `CPU_SUSPEND` and SBI `hart_suspend` work with argument 0 and are a plain wait.

**Apply:**
- What is tested in QEMU is that CPUs wake again (`idle-states` scenario), never that anything is saved.
- A system call that answers `InvalidSyscall` although the kernel has a case for it: look at `SyscallNumber.Count` first.
