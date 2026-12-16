/*
 * x64 kernel entry. Limine (base revision 6) jumps here in long mode on its own stack, with interrupts
 * off and SSE disabled. .NET code uses SSE, so it is enabled before any C# runs.
 */

    .text
    .global _start
    .type _start, @function
_start:
    /* CR0: clear EM (bit 2) so SSE instructions do not fault; set MP (bit 1). */
    mov %cr0, %rax
    and $~(1 << 2), %rax
    or $(1 << 1), %rax
    mov %rax, %cr0
    /* CR4: OSFXSR (bit 9) enables SSE; OSXMMEXCPT (bit 10) reports SIMD faults as #XM. */
    mov %cr4, %rax
    or $((1 << 9) | (1 << 10)), %rax
    mov %rax, %cr4

    /* System V: the stack is 16-byte aligned at the call; rbp = 0 ends a debugger's backtrace. */
    and $-16, %rsp
    xor %ebp, %ebp
    lea dk_limine_requests(%rip), %rdi
    call kmain

    /* kmain does not return; if it does, stop here. */
1:  cli
    hlt
    jmp 1b
    .size _start, . - _start
