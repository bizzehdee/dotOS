/*
 * Where a CPU that was stopped starts again (#101). X64Smp copies the first part to a page below 1 MiB, where a SIPI has the CPU begin in real mode: CS is
 * the page's segment and IP is 0. What it needs is at 0x800 in the same page (X64Smp.CpuRestart). It goes straight to long mode, by turning protection and
 * paging on at once, with a table that maps this page at its physical address and the kernel where it always is.
 */
    .equ DATA, 0x800

    .text
    .balign 16
    .type dk_cpu_restart, @object           /* 16-bit code, which nothing in the kernel calls */
dk_cpu_restart:
    .code16
    cli
    cld
    mov %cs, %ax
    mov %ax, %ds
    lgdtl DATA + 24
    mov DATA + 44, %eax
    mov %eax, %cr4
    mov DATA + 40, %eax
    mov %eax, %cr3
    mov $0xC0000080, %ecx                   /* EFER: long mode, and no-execute, which the tables use */
    mov DATA + 48, %eax
    xor %edx, %edx
    wrmsr
    mov DATA + 52, %eax
    mov %eax, %cr0
    ljmpl *(DATA + 32)

    .code64
.Llong:
    mov $16, %eax
    mov %eax, %ds
    mov %eax, %es
    mov %eax, %ss
    xor %eax, %eax
    mov %eax, %fs
    mov %eax, %gs
    mov dk_cpu_restart + DATA + 56(%rip), %rsp
    mov dk_cpu_restart + DATA + 64(%rip), %rdi
    jmp *dk_cpu_restart + DATA + 72(%rip)
    .size dk_cpu_restart, . - dk_cpu_restart

/* And here, where the kernel is linked: rdi = the CpuLocal, on a stack of the kernel's, SSE on. */
    .type dk_cpu_restarted, @function
dk_cpu_restarted:
    .cfi_startproc
    .cfi_undefined %rip
    xor %ebp, %ebp
    call dk_ap_main
1:  cli
    hlt
    jmp 1b
    .cfi_endproc
    .size dk_cpu_restarted, . - dk_cpu_restarted

/*
 * void dk_sleep(ulong* stackTop): leaves a context switch's frame, tells the code above where (its StackTop), writes the caches back and puts the machine
 * to sleep (X64Sleep, #109). The CPU that wakes goes on in dk_context_resume with that frame, and so does this one when the machine stays awake.
 */
#include "Macros.S"
    .global dk_sleep
    .type dk_sleep, @function
dk_sleep:
    .cfi_startproc
    PUSH_CFI %rbp, %rbx, %r12, %r13, %r14, %r15
    sub $8, %rsp
    .cfi_adjust_cfa_offset 8
    fnstcw (%rsp)
    stmxcsr 4(%rsp)
    mov %rsp, (%rdi)
    wbinvd
    call dk_sleep_now
    jmp dk_context_resume
    .cfi_endproc
    .size dk_sleep, . - dk_sleep

/* ulong dk_cpu_restart_code(void), dk_cpu_restart_long_mode(void), dk_cpu_restarted_address(void): where each of the above is linked. */
    LEAF_CFI dk_cpu_restart_code, "lea dk_cpu_restart(%rip), %rax"

    LEAF_CFI dk_cpu_restart_long_mode, "lea .Llong(%rip), %rax"

    LEAF_CFI dk_cpu_restarted_address, "lea dk_cpu_restarted(%rip), %rax"

    LEAF_CFI dk_context_resume_address, "lea dk_context_resume(%rip), %rax"
