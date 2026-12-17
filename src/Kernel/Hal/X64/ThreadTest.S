/*
 * Test routines for the threads and preempt scenarios (#23, Core/Boot/ThreadScenarios.cs). Each loads
 * registers with patterns derived from its argument, lets other threads run, and returns a mask that is
 * 0 when every register still holds its pattern.
 */

    .text

    /* rax |= reg ^ (rdx + offset); rcx is scratch. */
    .macro CHECK_CALLEE offset, reg
    lea \offset(%rdx), %rcx
    xor \reg, %rcx
    or %rcx, %rax
    .endm

    .macro SET_GPR n, reg
    mov %rdi, \reg
    xor $\n, \reg
    .endm

    /* result |= reg ^ pattern ^ n, through rcx (the spent loop counter). */
    .macro CHECK_GPR n, reg
    mov (%rsp), %rcx
    xor $\n, %rcx
    xor \reg, %rcx
    or %rcx, 8(%rsp)
    .endm

    /* result |= rax ^ pattern ^ (0x100 + n). */
    .macro CHECK_FP n
    xor (%rsp), %rax
    xor $(0x100 + \n), %rax
    or %rax, 8(%rsp)
    .endm

/* ulong dk_test_callee_saved(ulong pattern): rbx, rbp, r12-r15 = pattern + 1..6, MXCSR rounding and the x87
   rounding control = pattern's low two bits, then dk_test_yield() (a switch to another thread), then a
   check. Only what a call preserves is tested: it is what a voluntary switch must keep. */
    .global dk_test_callee_saved
    .type dk_test_callee_saved, @function
dk_test_callee_saved:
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
    sub $40, %rsp                   /* 0 pattern, 8 saved MXCSR, 12 saved FCW, 16 scratch, 24 result */
    .cfi_adjust_cfa_offset 40
    mov %rdi, (%rsp)
    stmxcsr 8(%rsp)
    fnstcw 12(%rsp)
    mov %edi, %eax
    and $3, %eax
    mov %eax, %ecx
    shl $13, %eax
    or $0x1F80, %eax
    mov %eax, 16(%rsp)
    ldmxcsr 16(%rsp)
    shl $10, %ecx
    or $0x037F, %ecx
    mov %cx, 16(%rsp)
    fldcw 16(%rsp)
    lea 1(%rdi), %rbx
    lea 2(%rdi), %rbp
    lea 3(%rdi), %r12
    lea 4(%rdi), %r13
    lea 5(%rdi), %r14
    lea 6(%rdi), %r15
    call dk_test_yield
    xor %eax, %eax
    mov (%rsp), %rdx
    .irp pair, "1,%rbx", "2,%rbp", "3,%r12", "4,%r13", "5,%r14", "6,%r15"
    CHECK_CALLEE \pair
    .endr
    stmxcsr 16(%rsp)
    mov 16(%rsp), %ecx
    shr $13, %ecx
    and $3, %ecx
    mov %edx, %esi
    and $3, %esi
    xor %esi, %ecx
    or %rcx, %rax
    fnstcw 16(%rsp)
    movzwl 16(%rsp), %ecx
    shr $10, %ecx
    and $3, %ecx
    xor %esi, %ecx
    or %rcx, %rax
    ldmxcsr 8(%rsp)
    fldcw 12(%rsp)
    add $40, %rsp
    .cfi_adjust_cfa_offset -40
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
    .size dk_test_callee_saved, . - dk_test_callee_saved

/* ulong dk_test_spin_all(ulong pattern, ulong iterations): every general register but rsp and the loop
   counter rcx = pattern ^ n, xmm0-15 = pattern ^ (0x100 + n) in both halves, MXCSR rounding = pattern's
   low two bits; then a loop of `iterations` that never yields, during which the tick preempts it; then
   a check. A preemption keeps all of this in the trap frame on the thread's own stack. */
    .global dk_test_spin_all
    .type dk_test_spin_all, @function
dk_test_spin_all:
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
    sub $24, %rsp                   /* 0 pattern, 8 result, 16 saved MXCSR, 20 scratch */
    .cfi_adjust_cfa_offset 24
    mov %rdi, (%rsp)
    movq $0, 8(%rsp)
    stmxcsr 16(%rsp)
    mov %edi, %eax
    and $3, %eax
    shl $13, %eax
    or $0x1F80, %eax
    mov %eax, 20(%rsp)
    ldmxcsr 20(%rsp)
    mov %rsi, %rcx
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15
    mov %rdi, %rax
    xor $(0x100 + \n), %rax
    movq %rax, %xmm\n
    pinsrq $1, %rax, %xmm\n
    .endr
    .irp pair, "1,%rdx", "2,%rbx", "3,%rbp", "4,%rsi", "6,%r8", "7,%r9", "8,%r10", "9,%r11", "10,%r12", "11,%r13", "12,%r14", "13,%r15", "14,%rax"
    SET_GPR \pair
    .endr
    xor $5, %rdi
1:  dec %rcx
    jnz 1b
    .irp pair, "14,%rax", "1,%rdx", "2,%rbx", "3,%rbp", "4,%rsi", "5,%rdi", "6,%r8", "7,%r9", "8,%r10", "9,%r11", "10,%r12", "11,%r13", "12,%r14", "13,%r15"
    CHECK_GPR \pair
    .endr
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15
    movq %xmm\n, %rax
    CHECK_FP \n
    pextrq $1, %xmm\n, %rax
    CHECK_FP \n
    .endr
    stmxcsr 20(%rsp)
    mov 20(%rsp), %eax
    shr $13, %eax
    mov (%rsp), %rcx
    xor %ecx, %eax
    and $3, %eax
    or %rax, 8(%rsp)
    ldmxcsr 16(%rsp)
    mov 8(%rsp), %rax
    add $24, %rsp
    .cfi_adjust_cfa_offset -24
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
    .size dk_test_spin_all, . - dk_test_spin_all

