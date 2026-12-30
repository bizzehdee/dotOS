# A CPU that starts again has no boot loader

Established: 2026-12-30 (#101)

Limine's parking loop is in memory that the kernel takes back, so a CPU that was turned off starts at a physical address with paging off. Suspend (#109) comes back the same way. What differs from the first start:

- **riscv64:** no table with the code's physical address is needed. `stvec` gets the address the kernel is linked at, and the fetch after the write of `satp` faults to there. `stvec` wants a multiple of 4.
- **arm64:** PSCI starts a CPU at the highest level that is not secure, so at EL2 even when Limine left the kernel at EL1 (a CPU without VHE). QEMU does this with `-machine virt,virtualization=on` and the default `cortex-a72`. The frame it reads with its caches off has to be cleaned from the cache first.
- **x64:** CR3 is loaded while only its lower 32 bits can be, so the root of the table is below 4 GiB too. The frames below 1 MiB go to the first who asks, so they are kept when the frame allocator starts.
- The CPU that booted is not always CPU 0: on riscv64 OpenSBI picks one. A test must not take CPU 1 for one that can be turned off.

**Apply:** use `Cpus.BootIndex`, and `CpuHotPlugScenarios.Other` for the rest. Run the `cpu-hot-plug` scenario after any change to how a CPU starts.
