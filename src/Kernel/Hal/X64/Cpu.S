/* x64 instructions the C# HAL calls through [RuntimeImport]. System V calling convention. */

    .text

/* void dk_outb(ushort port, byte value) */
    .global dk_outb
    .type dk_outb, @function
dk_outb:
    mov %edi, %edx
    mov %esi, %eax
    outb %al, %dx
    ret
    .size dk_outb, . - dk_outb

/* byte dk_inb(ushort port) */
    .global dk_inb
    .type dk_inb, @function
dk_inb:
    mov %edi, %edx
    xor %eax, %eax
    inb %dx, %al
    ret
    .size dk_inb, . - dk_inb

/* void dk_halt_forever(void): interrupts off, then halt; never returns. */
    .global dk_halt_forever
    .type dk_halt_forever, @function
dk_halt_forever:
1:  cli
    hlt
    jmp 1b
    .size dk_halt_forever, . - dk_halt_forever

/* void dk_cpuid(uint leaf, uint subleaf, CpuidResult* result): stores eax, ebx, ecx, edx in that order. */
    .global dk_cpuid
    .type dk_cpuid, @function
dk_cpuid:
    push %rbx                       /* cpuid writes rbx, which System V makes callee-saved */
    mov %rdx, %r8
    mov %edi, %eax
    mov %esi, %ecx
    cpuid
    mov %eax, 0(%r8)
    mov %ebx, 4(%r8)
    mov %ecx, 8(%r8)
    mov %edx, 12(%r8)
    pop %rbx
    ret
    .size dk_cpuid, . - dk_cpuid

/* ulong dk_read_cr0(void) */
    .global dk_read_cr0
    .type dk_read_cr0, @function
dk_read_cr0:
    mov %cr0, %rax
    ret
    .size dk_read_cr0, . - dk_read_cr0

/* void dk_write_cr0(ulong value) */
    .global dk_write_cr0
    .type dk_write_cr0, @function
dk_write_cr0:
    mov %rdi, %cr0
    ret
    .size dk_write_cr0, . - dk_write_cr0

/* ulong dk_read_cr4(void) */
    .global dk_read_cr4
    .type dk_read_cr4, @function
dk_read_cr4:
    mov %cr4, %rax
    ret
    .size dk_read_cr4, . - dk_read_cr4

/* void dk_write_cr4(ulong value) */
    .global dk_write_cr4
    .type dk_write_cr4, @function
dk_write_cr4:
    mov %rdi, %cr4
    ret
    .size dk_write_cr4, . - dk_write_cr4

/* ulong dk_xgetbv(uint index): needs CR4.OSXSAVE. */
    .global dk_xgetbv
    .type dk_xgetbv, @function
dk_xgetbv:
    mov %edi, %ecx
    xgetbv
    shl $32, %rdx
    or %rdx, %rax
    ret
    .size dk_xgetbv, . - dk_xgetbv

/* void dk_xsetbv(uint index, ulong value): needs CR4.OSXSAVE. */
    .global dk_xsetbv
    .type dk_xsetbv, @function
dk_xsetbv:
    mov %edi, %ecx
    mov %rsi, %rax
    mov %rsi, %rdx
    shr $32, %rdx
    xsetbv
    ret
    .size dk_xsetbv, . - dk_xsetbv

/* ulong dk_rdmsr(uint msr) */
    .global dk_rdmsr
    .type dk_rdmsr, @function
dk_rdmsr:
    mov %edi, %ecx
    rdmsr
    shl $32, %rdx
    or %rdx, %rax
    ret
    .size dk_rdmsr, . - dk_rdmsr

/* void dk_wrmsr(uint msr, ulong value) */
    .global dk_wrmsr
    .type dk_wrmsr, @function
dk_wrmsr:
    mov %edi, %ecx
    mov %rsi, %rax
    mov %rsi, %rdx
    shr $32, %rdx
    wrmsr
    ret
    .size dk_wrmsr, . - dk_wrmsr

/* void dk_load_gdt(void* base, ushort limit, ushort codeSelector, ushort dataSelector): loads the GDT,
   then CS through a far return and the data segment registers, which keep stale descriptors otherwise. */
    .global dk_load_gdt
    .type dk_load_gdt, @function
dk_load_gdt:
    sub $16, %rsp
    mov %si, (%rsp)
    mov %rdi, 2(%rsp)
    lgdt (%rsp)
    add $16, %rsp
    movzwl %dx, %edx
    push %rdx
    lea 1f(%rip), %rax
    push %rax
    lretq
1:  mov %cx, %ds
    mov %cx, %es
    mov %cx, %fs
    mov %cx, %gs
    mov %cx, %ss
    ret
    .size dk_load_gdt, . - dk_load_gdt

/* void dk_load_idt(void* base, ushort limit) */
    .global dk_load_idt
    .type dk_load_idt, @function
dk_load_idt:
    sub $16, %rsp
    mov %si, (%rsp)
    mov %rdi, 2(%rsp)
    lidt (%rsp)
    add $16, %rsp
    ret
    .size dk_load_idt, . - dk_load_idt

/* void dk_load_task_register(ushort selector) */
    .global dk_load_task_register
    .type dk_load_task_register, @function
dk_load_task_register:
    ltr %di
    ret
    .size dk_load_task_register, . - dk_load_task_register

/* void dk_invalid_instruction(void): ud2, which raises #UD. */
    .global dk_invalid_instruction
    .type dk_invalid_instruction, @function
dk_invalid_instruction:
    ud2
    .size dk_invalid_instruction, . - dk_invalid_instruction
