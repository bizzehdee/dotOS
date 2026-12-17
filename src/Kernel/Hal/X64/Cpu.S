/* x64 instructions the C# HAL calls through [RuntimeImport]. System V calling convention.
   Every routine carries CFI, so the panic's unwinder (docs/toolchain.md, "Panics") can step out of
   one that traps; .cfi_startproc's default rule (CFA = rsp + 8, return address at CFA - 8) covers
   the ones that never move rsp. */

    .text

/* void dk_outb(ushort port, byte value) */
    .global dk_outb
    .type dk_outb, @function
dk_outb:
    .cfi_startproc
    mov %edi, %edx
    mov %esi, %eax
    outb %al, %dx
    ret
    .cfi_endproc
    .size dk_outb, . - dk_outb

/* byte dk_inb(ushort port) */
    .global dk_inb
    .type dk_inb, @function
dk_inb:
    .cfi_startproc
    mov %edi, %edx
    xor %eax, %eax
    inb %dx, %al
    ret
    .cfi_endproc
    .size dk_inb, . - dk_inb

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
    .global dk_read_cr0
    .type dk_read_cr0, @function
dk_read_cr0:
    .cfi_startproc
    mov %cr0, %rax
    ret
    .cfi_endproc
    .size dk_read_cr0, . - dk_read_cr0

/* void dk_write_cr0(ulong value) */
    .global dk_write_cr0
    .type dk_write_cr0, @function
dk_write_cr0:
    .cfi_startproc
    mov %rdi, %cr0
    ret
    .cfi_endproc
    .size dk_write_cr0, . - dk_write_cr0

/* ulong dk_read_cr4(void) */
    .global dk_read_cr4
    .type dk_read_cr4, @function
dk_read_cr4:
    .cfi_startproc
    mov %cr4, %rax
    ret
    .cfi_endproc
    .size dk_read_cr4, . - dk_read_cr4

/* void dk_write_cr4(ulong value) */
    .global dk_write_cr4
    .type dk_write_cr4, @function
dk_write_cr4:
    .cfi_startproc
    mov %rdi, %cr4
    ret
    .cfi_endproc
    .size dk_write_cr4, . - dk_write_cr4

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
    .global dk_load_task_register
    .type dk_load_task_register, @function
dk_load_task_register:
    .cfi_startproc
    ltr %di
    ret
    .cfi_endproc
    .size dk_load_task_register, . - dk_load_task_register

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
    .global dk_read_cr3
    .type dk_read_cr3, @function
dk_read_cr3:
    .cfi_startproc
    mov %cr3, %rax
    ret
    .cfi_endproc
    .size dk_read_cr3, . - dk_read_cr3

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
    .global dk_invalidate_page
    .type dk_invalidate_page, @function
dk_invalidate_page:
    .cfi_startproc
    invlpg (%rdi)
    ret
    .cfi_endproc
    .size dk_invalidate_page, . - dk_invalidate_page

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
    .global dk_interrupts_enable
    .type dk_interrupts_enable, @function
dk_interrupts_enable:
    .cfi_startproc
    sti
    ret
    .cfi_endproc
    .size dk_interrupts_enable, . - dk_interrupts_enable

    .global dk_interrupts_disable
    .type dk_interrupts_disable, @function
dk_interrupts_disable:
    .cfi_startproc
    cli
    ret
    .cfi_endproc
    .size dk_interrupts_disable, . - dk_interrupts_disable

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
    .global dk_spin_wait_hint
    .type dk_spin_wait_hint, @function
dk_spin_wait_hint:
    .cfi_startproc
    pause
    ret
    .cfi_endproc
    .size dk_spin_wait_hint, . - dk_spin_wait_hint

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

/* Device register accesses: one access of exactly the width asked for, which the JIT can neither merge,
   split nor reorder, as it might a plain pointer dereference.
   uint dk_mmio_read32(ulong address), void dk_mmio_write32(ulong address, uint value),
   ulong dk_mmio_read64(ulong address) */
    .global dk_mmio_read32
    .type dk_mmio_read32, @function
dk_mmio_read32:
    .cfi_startproc
    mov (%rdi), %eax
    ret
    .cfi_endproc
    .size dk_mmio_read32, . - dk_mmio_read32

    .global dk_mmio_write32
    .type dk_mmio_write32, @function
dk_mmio_write32:
    .cfi_startproc
    mov %esi, (%rdi)
    ret
    .cfi_endproc
    .size dk_mmio_write32, . - dk_mmio_write32

    .global dk_mmio_read64
    .type dk_mmio_read64, @function
dk_mmio_read64:
    .cfi_startproc
    mov (%rdi), %rax
    ret
    .cfi_endproc
    .size dk_mmio_read64, . - dk_mmio_read64

/* uint dk_inl(ushort port) */
    .global dk_inl
    .type dk_inl, @function
dk_inl:
    .cfi_startproc
    mov %edi, %edx
    inl %dx, %eax
    ret
    .cfi_endproc
    .size dk_inl, . - dk_inl

/* ulong dk_ap_entry_address(void): where Limine sends the other CPUs (Entry.S). */
    .global dk_ap_entry_address
    .type dk_ap_entry_address, @function
dk_ap_entry_address:
    .cfi_startproc
    lea dk_ap_entry(%rip), %rax
    ret
    .cfi_endproc
    .size dk_ap_entry_address, . - dk_ap_entry_address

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
    .global dk_cpu_local
    .type dk_cpu_local, @function
dk_cpu_local:
    .cfi_startproc
    mov %gs:0, %rax
    ret
    .cfi_endproc
    .size dk_cpu_local, . - dk_cpu_local

/* void dk_write_cr3(ulong value): CR3 as given; with CR4.PCIDE, bits 11:0 are the PCID and bit 63 keeps
   that PCID's TLB entries (#29). Global entries are kept either way. */
    .global dk_write_cr3
    .type dk_write_cr3, @function
dk_write_cr3:
    .cfi_startproc
    mov %rdi, %cr3
    ret
    .cfi_endproc
    .size dk_write_cr3, . - dk_write_cr3

/* void dk_invpcid_single(ulong pcid): INVPCID type 1, every non-global entry tagged with the PCID, on
   this CPU (Intel SDM Vol. 2A, INVPCID). The descriptor is { pcid, linear address 0 }. */
    .global dk_invpcid_single
    .type dk_invpcid_single, @function
dk_invpcid_single:
    .cfi_startproc
    sub $16, %rsp
    .cfi_adjust_cfa_offset 16
    mov %rdi, (%rsp)
    movq $0, 8(%rsp)
    mov $1, %eax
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
