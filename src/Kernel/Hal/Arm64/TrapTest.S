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
    PAIRS stp, sp, 0, 16, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29, x30
    PAIRS stp, sp, 96, 16, d8, d9, d10, d11, d12, d13, d14, d15
    mrs x9, fpcr
    str x9, [sp, #160]

    mov x9, #(3 << 22)              /* FPCR.RMode = 0b11, round toward zero */
    str x9, [x0, #STATE_CONTROL_IN]
    msr fpcr, x9
    add x9, x0, #STATE_FP_IN
    PAIRS ldp, x9, 0, 32, q0, q1, q2, q3, q4, q5, q6, q7, q8, q9, q10, q11, q12, q13, q14, q15, q16, q17, q18, q19, q20, q21, q22, q23, q24, q25, q26, q27, q28, q29, q30, q31
    PAIRS ldp, x0, STATE_GPR_IN, 16, x1, x2, x3, x4, x5, x6, x7, x8, x9, x10, x11, x12, x13, x14, x15, x16, x17, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29, x30

    brk #0

    PAIRS stp, x0, STATE_GPR_OUT, 16, x1, x2, x3, x4, x5, x6, x7, x8, x9, x10, x11, x12, x13, x14, x15, x16, x17, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29, x30
    add x9, x0, #STATE_FP_OUT
    PAIRS stp, x9, 0, 32, q0, q1, q2, q3, q4, q5, q6, q7, q8, q9, q10, q11, q12, q13, q14, q15, q16, q17, q18, q19, q20, q21, q22, q23, q24, q25, q26, q27, q28, q29, q30, q31
    mrs x9, fpcr
    str x9, [x0, #STATE_CONTROL_OUT]
    mov w9, #30
    str w9, [x0, #STATE_GPR_COUNT]
    mov w9, #512
    str w9, [x0, #STATE_FP_BYTES]

    ldr x9, [sp, #160]
    msr fpcr, x9
    PAIRS ldp, sp, 144, -16, d14, d15, d12, d13, d10, d11, d8, d9
    PAIRS ldp, sp, 80, -16, x29, x30, x27, x28, x25, x26, x23, x24, x21, x22, x19, x20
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
    PAIRS stp, sp, 16, 16, d10, d11, d12, d13, d14, d15
    movi v0.2d, #0xffffffffffffffff
    WITH mov, v0.16b, v1.16b, v2.16b, v3.16b, v4.16b, v5.16b, v6.16b, v7.16b, v8.16b, v9.16b, v10.16b, v11.16b, v12.16b, v13.16b, v14.16b, v15.16b, v16.16b, v17.16b, v18.16b, v19.16b, v20.16b, v21.16b, v22.16b, v23.16b, v24.16b, v25.16b, v26.16b, v27.16b, v28.16b, v29.16b, v30.16b, v31.16b
    PAIRS ldp, sp, 48, -16, d14, d15, d12, d13, d10, d11
    ldp d8, d9, [sp], #64           /* writing d8-d15 zeroes the upper halves */
    msr fpcr, xzr
    WITH mov, #-1, x0, x1, x2, x3, x4, x5, x6, x7, x8, x9, x10, x11, x12, x13, x14, x15, x16, x17
    ret
    .size dk_test_trap_clobber, . - dk_test_trap_clobber

/* ulong dk_test_sign(ulong value): its signature under the kernel's key (#105), 0 where return addresses are not signed. */
    .global dk_test_sign
    .type dk_test_sign, @function
dk_test_sign:
    mov x17, x0
    mov x16, #0
    hint #8                         /* pacia1716 */
    eor x0, x17, x0
    lsr x0, x0, #48
    ret
    .size dk_test_sign, . - dk_test_sign

/* void dk_test_forge_return(ulong target): writes target over the return address that the calling C# function saved. */
    LEAF dk_test_forge_return, "str x0, [x29, #8]"
