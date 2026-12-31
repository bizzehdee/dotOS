/*
 * x64 kernel-thread context switch (#23, wiki page Threads-and-processors). The switch is
 * an ordinary System V call, so it saves only what a call must preserve: rbx, rbp, r12-r15, and the
 * MXCSR and x87 control words. Its frame, from the saved stack pointer up:
 *   +0 x87 control word (2 bytes), +4 MXCSR, +8 r15, +16 r14, +24 r13, +32 r12, +40 rbx, +48 rbp,
 *   +56 return address.
 * A new thread's first frame (dk_context_prepare) has the same layout, returning into
 * dk_thread_trampoline with the stack 16-byte aligned, as before a call.
 */

    .equ SWITCH_FRAME, 56           /* up to the return address */
    .equ DEFAULT_FCW, 0x037F        /* round to nearest, extended precision, every exception masked */
    .equ DEFAULT_MXCSR, 0x1F80      /* round to nearest, every exception masked */

    .text

/* void dk_context_switch(ulong* saveStackPointer, ulong next) */
    .global dk_context_switch
    .type dk_context_switch, @function
dk_context_switch:
    .cfi_startproc
    push %rbp
    .cfi_adjust_cfa_offset 8
    push %rbx
    .cfi_adjust_cfa_offset 8
    push %r12
    .cfi_adjust_cfa_offset 8
    push %r13
    .cfi_adjust_cfa_offset 8
    push %r14
    .cfi_adjust_cfa_offset 8
    push %r15
    .cfi_adjust_cfa_offset 8
    sub $8, %rsp
    .cfi_adjust_cfa_offset 8
    fnstcw (%rsp)
    stmxcsr 4(%rsp)
    mov %rsp, (%rdi)
    /* The next thread's frame has the same layout, so the CFI above describes it too. */
    mov %rsi, %rsp
    .global dk_context_resume       /* with such a frame at rsp, as after a sleep (Restart.S) */
dk_context_resume:
    fldcw (%rsp)
    ldmxcsr 4(%rsp)
    add $8, %rsp
    .cfi_adjust_cfa_offset -8
    pop %r15
    .cfi_adjust_cfa_offset -8
    pop %r14
    .cfi_adjust_cfa_offset -8
    pop %r13
    .cfi_adjust_cfa_offset -8
    pop %r12
    .cfi_adjust_cfa_offset -8
    pop %rbx
    .cfi_adjust_cfa_offset -8
    pop %rbp
    .cfi_adjust_cfa_offset -8
    ret
    .cfi_endproc
    .size dk_context_switch, . - dk_context_switch

/* ulong dk_context_prepare(ulong stackTop): stackTop 16-byte aligned. Above the return address, two
   zero quads, so the trampoline starts with rsp 16-byte aligned and a zero where a caller's return
   address would be. */
    .global dk_context_prepare
    .type dk_context_prepare, @function
dk_context_prepare:
    .cfi_startproc
    lea -(16 + 8 + SWITCH_FRAME)(%rdi), %rax
    movq $0, 64(%rax)
    movq $0, 72(%rax)
    lea dk_thread_trampoline(%rip), %rcx
    mov %rcx, 56(%rax)
    xor %ecx, %ecx
    .irp offset, 8,16,24,32,40,48
    mov %rcx, \offset(%rax)
    .endr
    movl $DEFAULT_FCW, (%rax)
    movl $DEFAULT_MXCSR, 4(%rax)
    ret
    .cfi_endproc
    .size dk_context_prepare, . - dk_context_prepare

/* Where a new thread's first switch returns: calls dk_thread_entry(), which never returns. */
    .global dk_thread_trampoline
    .type dk_thread_trampoline, @function
dk_thread_trampoline:
    .cfi_startproc
    .cfi_undefined %rip             /* a thread's outermost frame: a backtrace ends here */
    xor %ebp, %ebp
    call dk_thread_entry
    ud2
    .cfi_endproc
    .size dk_thread_trampoline, . - dk_thread_trampoline
