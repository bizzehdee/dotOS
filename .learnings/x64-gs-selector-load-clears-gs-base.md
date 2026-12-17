# Loading a selector into GS resets the GS base

Established: 2026-12-17

In 64-bit mode, `mov %reg, %gs` loads the descriptor's base (0 for a flat data segment) into the GS base,
overwriting whatever `IA32_GS_BASE` (MSR `0xC0000101`) held. The kernel keeps its per-CPU pointer in the GS
base, and `dk_load_gdt` reloads every data segment register after `lgdt`, so a CPU that set its per-CPU
pointer and then loaded its own GDT read `%gs:0` from address 0 and page-faulted, again and again.

**Evidence:** on 2026-12-17 the first `-smp 4` boot hung after "4 CPUs reported"; QEMU's `-d int` log showed
each AP page-faulting at `dk_cpu_local` (`movq %gs:0x0, %rax`) with CR2 = 0, after `dk_set_cpu_local` had
run (the CpuLocal address was in rbx). `dk_load_gdt` now saves the GS base before the selector loads and
writes it back after, and the APs came online.

**Apply:** read before writing code that loads FS or GS selectors, or that sets the per-CPU pointer before a
GDT load. `swapgs` (M6) swaps with `IA32_KERNEL_GS_BASE` and has the same concern.
