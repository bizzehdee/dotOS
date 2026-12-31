/*
 * The trap test scenario's register round trip (src/Kernel/Core/Boot/TrapScenarios.cs). Offsets are
 * those of TrapTestState. Test code only: nothing else calls these.
 */

#include "Macros.S"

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
    WITH push, %rbx, %rbp, %r12, %r13, %r14, %r15
    sub $8, %rsp
    stmxcsr (%rsp)
    .cfi_adjust_cfa_offset 56

    movl $TEST_MXCSR, STATE_CONTROL_IN(%rdi)
    ldmxcsr STATE_CONTROL_IN(%rdi)
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15
    movdqu STATE_FP_IN + 16 * \n(%rdi), %xmm\n
    .endr
    LOAD_EACH mov, %rdi, STATE_GPR_IN, %rax, %rbx, %rcx, %rdx, %rsi, %rbp, %r8, %r9, %r10, %r11, %r12, %r13, %r14, %r15

    int3

    STORE_EACH mov, %rdi, STATE_GPR_OUT, %rax, %rbx, %rcx, %rdx, %rsi, %rbp, %r8, %r9, %r10, %r11, %r12, %r13, %r14, %r15
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15
    movdqu %xmm\n, STATE_FP_OUT + 16 * \n(%rdi)
    .endr
    stmxcsr STATE_CONTROL_OUT(%rdi)
    movl $14, STATE_GPR_COUNT(%rdi)
    movl $256, STATE_FP_BYTES(%rdi)

    ldmxcsr (%rsp)
    add $8, %rsp
    WITH pop, %r15, %r14, %r13, %r12, %rbp, %rbx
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
    FROM mov, %rax, %rcx, %rdx, %rsi, %rdi, %r8, %r9, %r10, %r11
    ret
    .cfi_endproc
    .size dk_test_trap_clobber, . - dk_test_trap_clobber

/* Return addresses are not signed here (#105): ulong dk_test_sign(ulong value) is 0, and the scenario never gets to
   dk_test_forge_return. */
    .global dk_test_sign
    .type dk_test_sign, @function
dk_test_sign:
    xorl %eax, %eax
    ret
    .size dk_test_sign, . - dk_test_sign

    .global dk_test_forge_return
    .type dk_test_forge_return, @function
dk_test_forge_return:
    ud2
    .size dk_test_forge_return, . - dk_test_forge_return
