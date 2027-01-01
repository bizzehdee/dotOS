# Code written through one address and run through another needs the whole instruction cache dropped

Established: 2026-12-22

On arm64, `IC IVAU` drops only the lines for the virtual address it is given when the instruction cache is VIPT, as the
Cortex-A53's is. The kernel writes code through the direct map and the program runs it at a user address, so invalidating
the address written can leave stale lines. "The only architecturally-guaranteed way to invalidate all aliases of a PA from a
VIPT instruction cache is to invalidate the entire instruction cache" (Arm ARM DDI 0487N.a, "Instruction caches"). Cleaning
the data cache by the direct-map address is fine. On riscv64 `fence.i` covers every address but only the hart that runs it.

**Evidence:** #116, from the manuals. No test can show stale instructions: QEMU keeps its caches coherent.

**Apply:** put code into an executable mapping only through `Core/Mm/InstructionCache`, with no lock held, before the mapping
exists. Code that may be running already (a debugger's breakpoint, #193) also needs every CPU interrupted, which is
`TlbShootdown.SynchroniseRunningInstructions`: no cache operation drops what a CPU has decoded. Do not optimise it to `IC IVAU` or skip it on `CTR_EL0.DIC` without a board to measure on.
