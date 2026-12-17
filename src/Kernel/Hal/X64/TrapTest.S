/*
 * The trap test scenario's register round trip (src/Kernel/Core/Boot/TrapScenarios.cs). Offsets are
 * those of TrapTestState. Test code only: nothing else calls these.
 */

    .equ STATE_GPR_IN, 0
    .equ STATE_GPR_OUT, 256
    .equ STATE_FP_IN, 512
    .equ STATE_FP_OUT, 1024
    .equ STATE_CONTROL_IN, 1536
    .equ STATE_CONTROL_OUT, 1544
    .equ STATE_GPR_COUNT, 1552
    .equ STATE_FP_BYTES, 1556

    /* MXCSR with every exception masked and rounding toward zero: not the default 0x1F80. */
    .equ TEST_MXCSR, 0x7F80
    .equ DEFAULT_MXCSR, 0x1F80

    .text

/*
 * void dk_test_trap_roundtrip(TrapTestState* state): loads GprIn into rax, rbx, rcx, rdx, rsi, rbp and
 * r8-r15 (rdi keeps state), FpIn into xmm0-xmm15 and TEST_MXCSR into MXCSR, executes int3, then stores
 * the same registers into GprOut, FpOut and ControlOut. Callee-saved registers and MXCSR are restored.
 */
    .global dk_test_trap_roundtrip
    .type dk_test_trap_roundtrip, @function
dk_test_trap_roundtrip:
    .cfi_startproc
    push %rbx
    push %rbp
    push %r12
    push %r13
    push %r14
    push %r15
    sub $8, %rsp
    stmxcsr (%rsp)
    .cfi_adjust_cfa_offset 56

    movl $TEST_MXCSR, STATE_CONTROL_IN(%rdi)
    ldmxcsr STATE_CONTROL_IN(%rdi)
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15
    movdqu STATE_FP_IN + 16 * \n(%rdi), %xmm\n
    .endr
    mov STATE_GPR_IN + 0(%rdi), %rax
    mov STATE_GPR_IN + 8(%rdi), %rbx
    mov STATE_GPR_IN + 16(%rdi), %rcx
    mov STATE_GPR_IN + 24(%rdi), %rdx
    mov STATE_GPR_IN + 32(%rdi), %rsi
    mov STATE_GPR_IN + 40(%rdi), %rbp
    mov STATE_GPR_IN + 48(%rdi), %r8
    mov STATE_GPR_IN + 56(%rdi), %r9
    mov STATE_GPR_IN + 64(%rdi), %r10
    mov STATE_GPR_IN + 72(%rdi), %r11
    mov STATE_GPR_IN + 80(%rdi), %r12
    mov STATE_GPR_IN + 88(%rdi), %r13
    mov STATE_GPR_IN + 96(%rdi), %r14
    mov STATE_GPR_IN + 104(%rdi), %r15

    int3

    mov %rax, STATE_GPR_OUT + 0(%rdi)
    mov %rbx, STATE_GPR_OUT + 8(%rdi)
    mov %rcx, STATE_GPR_OUT + 16(%rdi)
    mov %rdx, STATE_GPR_OUT + 24(%rdi)
    mov %rsi, STATE_GPR_OUT + 32(%rdi)
    mov %rbp, STATE_GPR_OUT + 40(%rdi)
    mov %r8, STATE_GPR_OUT + 48(%rdi)
    mov %r9, STATE_GPR_OUT + 56(%rdi)
    mov %r10, STATE_GPR_OUT + 64(%rdi)
    mov %r11, STATE_GPR_OUT + 72(%rdi)
    mov %r12, STATE_GPR_OUT + 80(%rdi)
    mov %r13, STATE_GPR_OUT + 88(%rdi)
    mov %r14, STATE_GPR_OUT + 96(%rdi)
    mov %r15, STATE_GPR_OUT + 104(%rdi)
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15
    movdqu %xmm\n, STATE_FP_OUT + 16 * \n(%rdi)
    .endr
    stmxcsr STATE_CONTROL_OUT(%rdi)
    movl $14, STATE_GPR_COUNT(%rdi)
    movl $256, STATE_FP_BYTES(%rdi)

    ldmxcsr (%rsp)
    add $8, %rsp
    pop %r15
    pop %r14
    pop %r13
    pop %r12
    pop %rbp
    pop %rbx
    .cfi_adjust_cfa_offset -56
    ret
    .cfi_endproc
    .size dk_test_trap_roundtrip, . - dk_test_trap_roundtrip

/*
 * void dk_test_trap_clobber(void): overwrites every register the System V ABI lets a callee change,
 * xmm0-xmm15 included, and resets MXCSR to its default.
 */
    .global dk_test_trap_clobber
    .type dk_test_trap_clobber, @function
dk_test_trap_clobber:
    .cfi_startproc
    pcmpeqd %xmm0, %xmm0
    .irp n, 1,2,3,4,5,6,7,8,9,10,11,12,13,14,15
    movdqa %xmm0, %xmm\n
    .endr
    pushq $DEFAULT_MXCSR
    .cfi_adjust_cfa_offset 8
    ldmxcsr (%rsp)
    add $8, %rsp
    .cfi_adjust_cfa_offset -8
    mov $-1, %rax
    mov %rax, %rcx
    mov %rax, %rdx
    mov %rax, %rsi
    mov %rax, %rdi
    mov %rax, %r8
    mov %rax, %r9
    mov %rax, %r10
    mov %rax, %r11
    ret
    .cfi_endproc
    .size dk_test_trap_clobber, . - dk_test_trap_clobber
