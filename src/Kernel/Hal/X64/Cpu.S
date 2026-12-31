/* x64 instructions the C# HAL calls through [RuntimeImport]. System V calling convention.
   Every routine carries CFI, so the panic's unwinder (wiki page Traps-and-panics) can step out of
   one that traps; .cfi_startproc's default rule (CFA = rsp + 8, return address at CFA - 8) covers
   the ones that never move rsp. */

#include "Macros.S"

    .text

/* uint dk_inb(ushort port), dk_inw and dk_inl; void dk_outb(ushort port, uint value), dk_outw and dk_outl. */
    .macro PORT_IN name, register
    .global \name
    .type \name, @function
\name:
    .cfi_startproc
    mov %edi, %edx
    xor %eax, %eax
    in %dx, \register
    ret
    .cfi_endproc
    .size \name, . - \name
    .endm

    .macro PORT_OUT name, register
    .global \name
    .type \name, @function
\name:
    .cfi_startproc
    mov %edi, %edx
    mov %esi, %eax
    out \register, %dx
    ret
    .cfi_endproc
    .size \name, . - \name
    .endm

    PORT_IN dk_inb, %al
    PORT_IN dk_inw, %ax
    PORT_IN dk_inl, %eax
    PORT_OUT dk_outb, %al
    PORT_OUT dk_outw, %ax
    PORT_OUT dk_outl, %eax

/* void dk_halt_forever(void): interrupts off, then halt; never returns. */
    .global dk_halt_forever
    .type dk_halt_forever, @function
dk_halt_forever:
    .cfi_startproc
1:  cli
    hlt
    jmp 1b
    .cfi_endproc
    .size dk_halt_forever, . - dk_halt_forever

/* void dk_cpuid(uint leaf, uint subleaf, CpuidResult* result): stores eax, ebx, ecx, edx in that order. */
    .global dk_cpuid
    .type dk_cpuid, @function
dk_cpuid:
    .cfi_startproc
    push %rbx                       /* cpuid writes rbx, which System V makes callee-saved */
    .cfi_adjust_cfa_offset 8
    .cfi_rel_offset %rbx, 0
    mov %rdx, %r8
    mov %edi, %eax
    mov %esi, %ecx
    cpuid
    mov %eax, 0(%r8)
    mov %ebx, 4(%r8)
    mov %ecx, 8(%r8)
    mov %edx, 12(%r8)
    pop %rbx
    .cfi_adjust_cfa_offset -8
    .cfi_restore %rbx
    ret
    .cfi_endproc
    .size dk_cpuid, . - dk_cpuid

/* ulong dk_read_cr0(void) */
    LEAF_CFI dk_read_cr0, "mov %cr0, %rax"

/* void dk_write_cr0(ulong value) */
    LEAF_CFI dk_write_cr0, "mov %rdi, %cr0"

/* ulong dk_read_cr4(void) */
    LEAF_CFI dk_read_cr4, "mov %cr4, %rax"

/* void dk_write_cr4(ulong value) */
    LEAF_CFI dk_write_cr4, "mov %rdi, %cr4"

/* ulong dk_xgetbv(uint index): needs CR4.OSXSAVE. */
    .global dk_xgetbv
    .type dk_xgetbv, @function
dk_xgetbv:
    .cfi_startproc
    mov %edi, %ecx
    xgetbv
    shl $32, %rdx
    or %rdx, %rax
    ret
    .cfi_endproc
    .size dk_xgetbv, . - dk_xgetbv

/* void dk_xsetbv(uint index, ulong value): needs CR4.OSXSAVE. */
    .global dk_xsetbv
    .type dk_xsetbv, @function
dk_xsetbv:
    .cfi_startproc
    mov %edi, %ecx
    mov %rsi, %rax
    mov %rsi, %rdx
    shr $32, %rdx
    xsetbv
    ret
    .cfi_endproc
    .size dk_xsetbv, . - dk_xsetbv

/* ulong dk_rdmsr(uint msr) */
    .global dk_rdmsr
    .type dk_rdmsr, @function
dk_rdmsr:
    .cfi_startproc
    mov %edi, %ecx
    rdmsr
    shl $32, %rdx
    or %rdx, %rax
    ret
    .cfi_endproc
    .size dk_rdmsr, . - dk_rdmsr

/* void dk_wrmsr(uint msr, ulong value) */
    .global dk_wrmsr
    .type dk_wrmsr, @function
dk_wrmsr:
    .cfi_startproc
    mov %edi, %ecx
    mov %rsi, %rax
    mov %rsi, %rdx
    shr $32, %rdx
    wrmsr
    ret
    .cfi_endproc
    .size dk_wrmsr, . - dk_wrmsr

/* void dk_load_gdt(void* base, ushort limit, ushort codeSelector, ushort dataSelector): loads the GDT,
   then CS through a far return and the data segment registers, which keep stale descriptors otherwise.
   The GS base survives. */
    .global dk_load_gdt
    .type dk_load_gdt, @function
dk_load_gdt:
    .cfi_startproc
    sub $16, %rsp
    .cfi_adjust_cfa_offset 16
    mov %si, (%rsp)
    mov %rdi, 2(%rsp)
    lgdt (%rsp)
    add $16, %rsp
    .cfi_adjust_cfa_offset -16
    movzwl %dx, %edx
    push %rdx
    .cfi_adjust_cfa_offset 8
    lea 1f(%rip), %rax
    push %rax
    .cfi_adjust_cfa_offset 8
    lretq
1:  .cfi_adjust_cfa_offset -16
    /* Loading a selector into GS sets the GS base from the descriptor (0), and the GS base is the per-CPU
       pointer (#24), so it is kept across the load. */
    mov %ecx, %r8d
    mov $0xC0000101, %ecx            /* IA32_GS_BASE */
    rdmsr
    mov %eax, %r9d
    mov %edx, %r10d
    mov %r8w, %ds
    mov %r8w, %es
    mov %r8w, %fs
    mov %r8w, %gs
    mov %r8w, %ss
    mov %r9d, %eax
    mov %r10d, %edx
    wrmsr
    ret
    .cfi_endproc
    .size dk_load_gdt, . - dk_load_gdt

/* void dk_load_idt(void* base, ushort limit) */
    .global dk_load_idt
    .type dk_load_idt, @function
dk_load_idt:
    .cfi_startproc
    sub $16, %rsp
    .cfi_adjust_cfa_offset 16
    mov %si, (%rsp)
    mov %rdi, 2(%rsp)
    lidt (%rsp)
    add $16, %rsp
    .cfi_adjust_cfa_offset -16
    ret
    .cfi_endproc
    .size dk_load_idt, . - dk_load_idt

/* void dk_load_task_register(ushort selector) */
    LEAF_CFI dk_load_task_register, "ltr %di"

/* void dk_invalid_instruction(void): ud2, which raises #UD. */
    .global dk_invalid_instruction
    .type dk_invalid_instruction, @function
dk_invalid_instruction:
    .cfi_startproc
    ud2
    .cfi_endproc
    .size dk_invalid_instruction, . - dk_invalid_instruction

/* void dk_capture_registers(ulong* values): the caller's registers as they will be once this returns,
   stored at their DWARF numbers (rbx 3, rbp 6, rsp 7, r12-r15 12-15, return address 16), so the
   caller can unwind its own stack while its frame is still live. */
    .global dk_capture_registers
    .type dk_capture_registers, @function
dk_capture_registers:
    .cfi_startproc
    mov %rbx, 3*8(%rdi)
    mov %rbp, 6*8(%rdi)
    lea 8(%rsp), %rax
    mov %rax, 7*8(%rdi)
    mov %r12, 12*8(%rdi)
    mov %r13, 13*8(%rdi)
    mov %r14, 14*8(%rdi)
    mov %r15, 15*8(%rdi)
    mov (%rsp), %rax
    mov %rax, 16*8(%rdi)
    ret
    .cfi_endproc
    .size dk_capture_registers, . - dk_capture_registers


/* ulong dk_read_cr3(void): the current top-level page table, with its flag and PCID bits. */
    LEAF_CFI dk_read_cr3, "mov %cr3, %rax"

/* void dk_switch_page_tables(ulong root): CR3 = root, then, if CR4.PGE is set, clears and sets it
   again, which drops global TLB entries too (Intel SDM Vol. 3A, "Invalidation of TLBs"). */
    .global dk_switch_page_tables
    .type dk_switch_page_tables, @function
dk_switch_page_tables:
    .cfi_startproc
    mov %rdi, %cr3
    mov %cr4, %rax
    test $(1 << 7), %rax
    jz 1f
    mov %rax, %rcx
    and $~(1 << 7), %rcx
    mov %rcx, %cr4
    mov %rax, %cr4
1:  ret
    .cfi_endproc
    .size dk_switch_page_tables, . - dk_switch_page_tables

/* void dk_invalidate_page(ulong address): invlpg, this CPU only. */
    LEAF_CFI dk_invalidate_page, "invlpg (%rdi)"

/* int dk_rdseed(ulong* value), int dk_rdrand(ulong* value): 1 and the value when the CPU delivered one
   (CF set), 0 otherwise. */
    .global dk_rdseed
    .type dk_rdseed, @function
dk_rdseed:
    .cfi_startproc
    rdseed %rax
    jnc 1f
    mov %rax, (%rdi)
    mov $1, %eax
    ret
1:  xor %eax, %eax
    ret
    .cfi_endproc
    .size dk_rdseed, . - dk_rdseed

    .global dk_rdrand
    .type dk_rdrand, @function
dk_rdrand:
    .cfi_startproc
    rdrand %rax
    jnc 1f
    mov %rax, (%rdi)
    mov $1, %eax
    ret
1:  xor %eax, %eax
    ret
    .cfi_endproc
    .size dk_rdrand, . - dk_rdrand

/* ulong dk_rdtsc(void): the time-stamp counter. */
    .global dk_rdtsc
    .type dk_rdtsc, @function
dk_rdtsc:
    .cfi_startproc
    rdtsc
    shl $32, %rdx
    or %rdx, %rax
    ret
    .cfi_endproc
    .size dk_rdtsc, . - dk_rdtsc

/* void dk_interrupts_enable(void), void dk_interrupts_disable(void) */
    LEAF_CFI dk_interrupts_enable, "sti"

    LEAF_CFI dk_interrupts_disable, "cli"

/* uint dk_interrupts_save_disable(void): 1 if interrupts were enabled (RFLAGS.IF, bit 9), then cli. */
    .global dk_interrupts_save_disable
    .type dk_interrupts_save_disable, @function
dk_interrupts_save_disable:
    .cfi_startproc
    pushfq
    .cfi_adjust_cfa_offset 8
    pop %rax
    .cfi_adjust_cfa_offset -8
    cli
    shr $9, %eax
    and $1, %eax
    ret
    .cfi_endproc
    .size dk_interrupts_save_disable, . - dk_interrupts_save_disable

/* uint dk_interrupts_enabled(void): 1 if RFLAGS.IF is set. */
    .global dk_interrupts_enabled
    .type dk_interrupts_enabled, @function
dk_interrupts_enabled:
    .cfi_startproc
    pushfq
    .cfi_adjust_cfa_offset 8
    pop %rax
    .cfi_adjust_cfa_offset -8
    shr $9, %eax
    and $1, %eax
    ret
    .cfi_endproc
    .size dk_interrupts_enabled, . - dk_interrupts_enabled

/* void dk_spin_wait_hint(void): pause, which tells the CPU this is a spin-wait loop. */
    LEAF_CFI dk_spin_wait_hint, "pause"

/* void dk_wait_for_interrupt(void): called with interrupts off. sti takes effect only after the next
   instruction, so no interrupt can slip in between it and hlt; hlt ends when one is taken. */
    .global dk_wait_for_interrupt
    .type dk_wait_for_interrupt, @function
dk_wait_for_interrupt:
    .cfi_startproc
    sti
    hlt
    cli
    ret
    .cfi_endproc
    .size dk_wait_for_interrupt, . - dk_wait_for_interrupt

/* void dk_wait_by_mwait(uint hint): the same in the C-state that the hint names (#102). It watches a word of this stack, which nobody writes: what ends
   the wait is an interrupt, and sti holds one back until mwait has begun, as above. */
    .global dk_wait_by_mwait
    .type dk_wait_by_mwait, @function
dk_wait_by_mwait:
    .cfi_startproc
    mov %rsp, %rax
    xor %ecx, %ecx
    xor %edx, %edx
    monitor
    mov %edi, %eax
    sti
    mwait
    cli
    ret
    .cfi_endproc
    .size dk_wait_by_mwait, . - dk_wait_by_mwait

/* Device registers: one access of exactly the width asked for, which the JIT can neither merge, split nor reorder.
   uint dk_mmio_read32(ulong address), void dk_mmio_write32(ulong address, uint value), and so on. They stay together: a
   fault in one of them, while firmware's code asked for the access (#63), is told by where it happened. */
    LEAF_CFI dk_mmio_read8, "movzbl (%rdi), %eax"

    LEAF_CFI dk_mmio_read16, "movzwl (%rdi), %eax"

    LEAF_CFI dk_mmio_read32, "mov (%rdi), %eax"

    LEAF_CFI dk_mmio_read64, "mov (%rdi), %rax"

    LEAF_CFI dk_mmio_write8, "mov %sil, (%rdi)"

    LEAF_CFI dk_mmio_write16, "mov %si, (%rdi)"

    LEAF_CFI dk_mmio_write32, "mov %esi, (%rdi)"

    LEAF_CFI dk_mmio_write64, "mov %rsi, (%rdi)"
dk_mmio_stubs_end:

    LEAF_CFI dk_flush_cache_line, "clflush (%rdi)"

/* ulong dk_mmio_first(void), ulong dk_mmio_end(void): where the stubs above start and end. */
    LEAF_CFI dk_mmio_first, "lea dk_mmio_read8(%rip), %rax"

    LEAF_CFI dk_mmio_end, "lea dk_mmio_stubs_end(%rip), %rax"

/* ulong dk_ap_entry_address(void): where Limine sends the other CPUs (Entry.S). */
    LEAF_CFI dk_ap_entry_address, "lea dk_ap_entry(%rip), %rax"

/* void dk_set_cpu_local(CpuLocal*): IA32_GS_BASE (MSR 0xC0000101). IA32_KERNEL_GS_BASE (0xC0000102), which
   swapgs exchanges it with on the way to user mode (#29), is set to 0: the user's GS base. */
    .global dk_set_cpu_local
    .type dk_set_cpu_local, @function
dk_set_cpu_local:
    .cfi_startproc
    mov $0xC0000101, %ecx
    mov %rdi, %rax
    mov %rdi, %rdx
    shr $32, %rdx
    wrmsr
    mov $0xC0000102, %ecx
    xor %eax, %eax
    xor %edx, %edx
    wrmsr
    ret
    .cfi_endproc
    .size dk_set_cpu_local, . - dk_set_cpu_local

/* CpuLocal* dk_cpu_local(void): the block's self pointer, at GS:0. */
    LEAF_CFI dk_cpu_local, "mov %gs:0, %rax"

/* void dk_write_cr3(ulong value): CR3 as given; with CR4.PCIDE, bits 11:0 are the PCID and bit 63 keeps
   that PCID's TLB entries (#29). Global entries are kept either way. */
    LEAF_CFI dk_write_cr3, "mov %rdi, %cr3"

/* void dk_invpcid_single(ulong pcid): INVPCID type 1, every non-global entry tagged with the PCID, on
   this CPU (Intel SDM Vol. 2A, INVPCID). The descriptor is { pcid, linear address 0 }.
   void dk_invpcid_all(void): type 2, every entry of every PCID. */
    .global dk_invpcid_all
    .type dk_invpcid_all, @function
dk_invpcid_all:
    .cfi_startproc
    xor %edi, %edi
    mov $2, %eax
    jmp 1f
    .cfi_endproc
    .size dk_invpcid_all, . - dk_invpcid_all

    .global dk_invpcid_single
    .type dk_invpcid_single, @function
dk_invpcid_single:
    .cfi_startproc
    mov $1, %eax
1:  sub $16, %rsp
    .cfi_adjust_cfa_offset 16
    mov %rdi, (%rsp)
    movq $0, 8(%rsp)
    invpcid (%rsp), %rax
    add $16, %rsp
    .cfi_adjust_cfa_offset -16
    ret
    .cfi_endproc
    .size dk_invpcid_single, . - dk_invpcid_single

/* ulong dk_read_fs_base(void), void dk_write_fs_base(ulong): IA32_FS_BASE (MSR 0xC0000100), the user
   TLS register (#29). */
    .global dk_read_fs_base
    .type dk_read_fs_base, @function
dk_read_fs_base:
    .cfi_startproc
    mov $0xC0000100, %ecx
    rdmsr
    shl $32, %rdx
    or %rdx, %rax
    ret
    .cfi_endproc
    .size dk_read_fs_base, . - dk_read_fs_base

    .global dk_write_fs_base
    .type dk_write_fs_base, @function
dk_write_fs_base:
    .cfi_startproc
    mov $0xC0000100, %ecx
    mov %rdi, %rax
    mov %rdi, %rdx
    shr $32, %rdx
    wrmsr
    ret
    .cfi_endproc
    .size dk_write_fs_base, . - dk_write_fs_base
