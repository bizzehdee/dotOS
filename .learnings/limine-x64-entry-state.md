# What Limine base revision 6 sets on x64

Established: 2026-12-16

At entry Limine has `CR0.PE`, `CR0.ET`, `CR0.WP` and `CR0.PG`, `CR4.PAE`, and `EFER.LME`/`LMA` set,
plus `EFER.NXE` when the CPU has NX. From base revision 5 every other CR0, CR4 and EFER bit is
clear, so SSE (`CR0.EM`/`MP`, `CR4.OSFXSR`), XSAVE (`CR4.OSXSAVE`), SMEP and SMAP are all off.
The IDT is undefined, interrupts are off, and the GDT is Limine's own, in reclaimable memory.

**Evidence:** `research/sources/limine-protocol-877c2d4/PROTOCOL.md`, the x86-64 entry machine
state ("PE is enabled (`cr0`) … WP is enabled … NX is enabled (`EFER`) (if it is available)" and
"All other `cr0`, `cr4`, and `EFER` bits … are cleared").

**Apply:** `Hal/X64/Entry.S` enables SSE before any C#; `X64Cpu.EnableFeatures` checks WP and NXE
(setting them if a future Limine stops doing so) and turns on XSAVE, SMEP and SMAP. The kernel must
load its own GDT and IDT before taking any exception (M1, #10).
