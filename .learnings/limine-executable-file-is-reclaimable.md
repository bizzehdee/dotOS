# Limine's executable file is in bootloader-reclaimable memory

Established: 2026-12-16

The Executable File response (`limine_file.address`) points at a copy of `kernel.elf` that Limine
read from disk into **bootloader-reclaimable** memory. It is not in the "executable and modules"
region, which holds the loaded segments and is smaller than the file. Reclaiming bootloader memory
frees it.

**Evidence:** x64 on 2026-12-16: the file at physical `0x39f34000` (size `0x37fe0`) is the start of
the reclaimable entry `0x39f34000–0x39f6bfff`; the executable-and-modules entry is 196 KiB, and the
file is 229 KB. After #13's reclaim the panic read freed memory: with zero-on-reclaim (#16) every
backtrace frame printed `?` (bug #111).

**Apply:** anything kept from a Limine response after boot must be copied first.
`KernelSymbols.KeepAcrossReclaim` copies the file into kernel-owned frames just before
`PhysicalMemory.ReclaimBootloaderMemory`, as `CommandLine.Capture` does for the command line.
