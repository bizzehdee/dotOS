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

    .equ SAVE_SIZE, 176             /* x19-x30, d8-d15, FPCR, rounded up to 16 */

    .text

/*
 * void dk_test_trap_roundtrip(TrapTestState* state): loads GprIn into x1-x30 (x0 keeps state), FpIn
 * into q0-q31 and FPCR.RMode = round toward zero, executes brk #0, then stores the same registers into
 * GprOut, FpOut and ControlOut. Callee-saved registers and FPCR are restored.
 */
    .global dk_test_trap_roundtrip
    .type dk_test_trap_roundtrip, @function
dk_test_trap_roundtrip:
    sub sp, sp, #SAVE_SIZE
    stp x19, x20, [sp, #0]
    stp x21, x22, [sp, #16]
    stp x23, x24, [sp, #32]
    stp x25, x26, [sp, #48]
    stp x27, x28, [sp, #64]
    stp x29, x30, [sp, #80]
    stp d8, d9, [sp, #96]
    stp d10, d11, [sp, #112]
    stp d12, d13, [sp, #128]
    stp d14, d15, [sp, #144]
    mrs x9, fpcr
    str x9, [sp, #160]

    mov x9, #(3 << 22)              /* FPCR.RMode = 0b11, round toward zero */
    str x9, [x0, #STATE_CONTROL_IN]
    msr fpcr, x9
    add x9, x0, #STATE_FP_IN
    ldp q0, q1, [x9, #0]
    ldp q2, q3, [x9, #32]
    ldp q4, q5, [x9, #64]
    ldp q6, q7, [x9, #96]
    ldp q8, q9, [x9, #128]
    ldp q10, q11, [x9, #160]
    ldp q12, q13, [x9, #192]
    ldp q14, q15, [x9, #224]
    ldp q16, q17, [x9, #256]
    ldp q18, q19, [x9, #288]
    ldp q20, q21, [x9, #320]
    ldp q22, q23, [x9, #352]
    ldp q24, q25, [x9, #384]
    ldp q26, q27, [x9, #416]
    ldp q28, q29, [x9, #448]
    ldp q30, q31, [x9, #480]
    ldp x1, x2, [x0, #STATE_GPR_IN + 0]
    ldp x3, x4, [x0, #STATE_GPR_IN + 16]
    ldp x5, x6, [x0, #STATE_GPR_IN + 32]
    ldp x7, x8, [x0, #STATE_GPR_IN + 48]
    ldp x9, x10, [x0, #STATE_GPR_IN + 64]
    ldp x11, x12, [x0, #STATE_GPR_IN + 80]
    ldp x13, x14, [x0, #STATE_GPR_IN + 96]
    ldp x15, x16, [x0, #STATE_GPR_IN + 112]
    ldp x17, x18, [x0, #STATE_GPR_IN + 128]
    ldp x19, x20, [x0, #STATE_GPR_IN + 144]
    ldp x21, x22, [x0, #STATE_GPR_IN + 160]
    ldp x23, x24, [x0, #STATE_GPR_IN + 176]
    ldp x25, x26, [x0, #STATE_GPR_IN + 192]
    ldp x27, x28, [x0, #STATE_GPR_IN + 208]
    ldp x29, x30, [x0, #STATE_GPR_IN + 224]

    brk #0

    stp x1, x2, [x0, #STATE_GPR_OUT + 0]
    stp x3, x4, [x0, #STATE_GPR_OUT + 16]
    stp x5, x6, [x0, #STATE_GPR_OUT + 32]
    stp x7, x8, [x0, #STATE_GPR_OUT + 48]
    stp x9, x10, [x0, #STATE_GPR_OUT + 64]
    stp x11, x12, [x0, #STATE_GPR_OUT + 80]
    stp x13, x14, [x0, #STATE_GPR_OUT + 96]
    stp x15, x16, [x0, #STATE_GPR_OUT + 112]
    stp x17, x18, [x0, #STATE_GPR_OUT + 128]
    stp x19, x20, [x0, #STATE_GPR_OUT + 144]
    stp x21, x22, [x0, #STATE_GPR_OUT + 160]
    stp x23, x24, [x0, #STATE_GPR_OUT + 176]
    stp x25, x26, [x0, #STATE_GPR_OUT + 192]
    stp x27, x28, [x0, #STATE_GPR_OUT + 208]
    stp x29, x30, [x0, #STATE_GPR_OUT + 224]
    add x9, x0, #STATE_FP_OUT
    stp q0, q1, [x9, #0]
    stp q2, q3, [x9, #32]
    stp q4, q5, [x9, #64]
    stp q6, q7, [x9, #96]
    stp q8, q9, [x9, #128]
    stp q10, q11, [x9, #160]
    stp q12, q13, [x9, #192]
    stp q14, q15, [x9, #224]
    stp q16, q17, [x9, #256]
    stp q18, q19, [x9, #288]
    stp q20, q21, [x9, #320]
    stp q22, q23, [x9, #352]
    stp q24, q25, [x9, #384]
    stp q26, q27, [x9, #416]
    stp q28, q29, [x9, #448]
    stp q30, q31, [x9, #480]
    mrs x9, fpcr
    str x9, [x0, #STATE_CONTROL_OUT]
    mov w9, #30
    str w9, [x0, #STATE_GPR_COUNT]
    mov w9, #512
    str w9, [x0, #STATE_FP_BYTES]

    ldr x9, [sp, #160]
    msr fpcr, x9
    ldp d14, d15, [sp, #144]
    ldp d12, d13, [sp, #128]
    ldp d10, d11, [sp, #112]
    ldp d8, d9, [sp, #96]
    ldp x29, x30, [sp, #80]
    ldp x27, x28, [sp, #64]
    ldp x25, x26, [sp, #48]
    ldp x23, x24, [sp, #32]
    ldp x21, x22, [sp, #16]
    ldp x19, x20, [sp, #0]
    add sp, sp, #SAVE_SIZE
    ret
    .size dk_test_trap_roundtrip, . - dk_test_trap_roundtrip

/*
 * void dk_test_trap_clobber(void): overwrites every register AAPCS64 lets a callee change: x0-x17,
 * q0-q7 and q16-q31 in full, and the upper halves of q8-q15, whose lower halves (d8-d15) it restores.
 * FPCR goes back to its default. x18, the platform register, is left alone.
 */
    .global dk_test_trap_clobber
    .type dk_test_trap_clobber, @function
dk_test_trap_clobber:
    stp d8, d9, [sp, #-64]!
    stp d10, d11, [sp, #16]
    stp d12, d13, [sp, #32]
    stp d14, d15, [sp, #48]
    movi v0.2d, #0xffffffffffffffff
    mov v1.16b, v0.16b
    mov v2.16b, v0.16b
    mov v3.16b, v0.16b
    mov v4.16b, v0.16b
    mov v5.16b, v0.16b
    mov v6.16b, v0.16b
    mov v7.16b, v0.16b
    mov v8.16b, v0.16b
    mov v9.16b, v0.16b
    mov v10.16b, v0.16b
    mov v11.16b, v0.16b
    mov v12.16b, v0.16b
    mov v13.16b, v0.16b
    mov v14.16b, v0.16b
    mov v15.16b, v0.16b
    mov v16.16b, v0.16b
    mov v17.16b, v0.16b
    mov v18.16b, v0.16b
    mov v19.16b, v0.16b
    mov v20.16b, v0.16b
    mov v21.16b, v0.16b
    mov v22.16b, v0.16b
    mov v23.16b, v0.16b
    mov v24.16b, v0.16b
    mov v25.16b, v0.16b
    mov v26.16b, v0.16b
    mov v27.16b, v0.16b
    mov v28.16b, v0.16b
    mov v29.16b, v0.16b
    mov v30.16b, v0.16b
    mov v31.16b, v0.16b
    ldp d14, d15, [sp, #48]
    ldp d12, d13, [sp, #32]
    ldp d10, d11, [sp, #16]
    ldp d8, d9, [sp], #64           /* writing d8-d15 zeroes the upper halves */
    msr fpcr, xzr
    mov x0, #-1
    mov x1, #-1
    mov x2, #-1
    mov x3, #-1
    mov x4, #-1
    mov x5, #-1
    mov x6, #-1
    mov x7, #-1
    mov x8, #-1
    mov x9, #-1
    mov x10, #-1
    mov x11, #-1
    mov x12, #-1
    mov x13, #-1
    mov x14, #-1
    mov x15, #-1
    mov x16, #-1
    mov x17, #-1
    ret
    .size dk_test_trap_clobber, . - dk_test_trap_clobber
