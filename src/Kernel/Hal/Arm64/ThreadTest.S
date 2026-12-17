/*
 * Test routines for the threads and preempt scenarios (#23, Core/Boot/ThreadScenarios.cs). Each loads
 * registers with patterns derived from its argument, lets other threads run, and returns a mask that is
 * 0 when every register still holds its pattern.
 */

    .equ PATTERN, 168               /* frame slots, after x19-x30 (0-95), d8-d15 (96-159) and FPCR (160) */
    .equ RESULT, 176

    .text

    /* Saves what this routine must preserve and makes x29 a frame record, for backtraces. */
    .macro SAVE_CALLEE_SAVED
    sub sp, sp, #192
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
    str x0, [sp, #PATTERN]
    str xzr, [sp, #RESULT]
    add x29, sp, #80
    .endm

    .macro RESTORE_CALLEE_SAVED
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
    add sp, sp, #192
    .endm

    /* FPCR.RMode (bits 23:22) = the pattern's low two bits. */
    .macro SET_ROUNDING
    and x9, x0, #3
    lsl x9, x9, #22
    msr fpcr, x9
    .endm

    /* result |= reg ^ (pattern + n), with x1 and x9 as scratch. */
    .macro CHECK_GPR n, reg
    ldr x1, [sp, #PATTERN]
    add x1, x1, #\n
    eor x1, x1, \reg
    ldr x9, [sp, #RESULT]
    orr x9, x9, x1
    str x9, [sp, #RESULT]
    .endm

    /* result |= x1 ^ (pattern + n), with x9 as scratch. */
    .macro CHECK_X1 n
    ldr x9, [sp, #PATTERN]
    add x9, x9, #\n
    eor x1, x1, x9
    ldr x9, [sp, #RESULT]
    orr x9, x9, x1
    str x9, [sp, #RESULT]
    .endm

    .macro CHECK_ROUNDING
    mrs x1, fpcr
    ubfx x1, x1, #22, #2
    ldr x9, [sp, #PATTERN]
    and x9, x9, #3
    eor x1, x1, x9
    ldr x9, [sp, #RESULT]
    orr x9, x9, x1
    str x9, [sp, #RESULT]
    .endm

/* ulong dk_test_callee_saved(ulong pattern): x19-x28 = pattern + 1..10, d8-d15 = pattern + 20..27, FPCR
   rounding = pattern's low two bits, then dk_test_yield() (a switch to another thread), then a check.
   Only what a call preserves is tested: it is what a voluntary switch must keep. */
    .global dk_test_callee_saved
    .type dk_test_callee_saved, @function
dk_test_callee_saved:
    SAVE_CALLEE_SAVED
    SET_ROUNDING
    .irp n, 19,20,21,22,23,24,25,26,27,28
    add x\n, x0, #(\n - 18)
    .endr
    .irp n, 8,9,10,11,12,13,14,15
    add x9, x0, #(\n + 12)
    fmov d\n, x9
    .endr
    bl dk_test_yield
    .irp n, 19,20,21,22,23,24,25,26,27,28
    CHECK_GPR (\n-18), x\n
    .endr
    .irp n, 8,9,10,11,12,13,14,15
    fmov x1, d\n
    CHECK_X1 (\n+12)
    .endr
    CHECK_ROUNDING
    ldr x0, [sp, #RESULT]
    RESTORE_CALLEE_SAVED
    ret
    .size dk_test_callee_saved, . - dk_test_callee_saved

/* ulong dk_test_spin_all(ulong pattern, ulong iterations): x0, x2-x28 and x30 = pattern + n, both halves
   of v0-v31 = pattern + 100 + n, FPCR rounding = pattern's low two bits; then a loop of `iterations` in
   x1 that never yields, during which the tick preempts it; then a check. x29 stays this frame's record. A
   preemption keeps all of this in the trap frame on the thread's own stack. */
    .global dk_test_spin_all
    .type dk_test_spin_all, @function
dk_test_spin_all:
    SAVE_CALLEE_SAVED
    SET_ROUNDING
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31
    add x9, x0, #(100 + \n)
    fmov d\n, x9
    mov v\n\().d[1], x9
    .endr
    .irp n, 2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,30
    add x\n, x0, #\n
    .endr
1:  subs x1, x1, #1
    b.ne 1b
    /* x9 first, before it serves as scratch: result = x9 ^ (pattern + 9). */
    ldr x1, [sp, #PATTERN]
    add x1, x1, #9
    eor x1, x1, x9
    str x1, [sp, #RESULT]
    .irp n, 0,2,3,4,5,6,7,8,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,30
    CHECK_GPR \n, x\n
    .endr
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31
    fmov x1, d\n
    CHECK_X1 (100+\n)
    mov x1, v\n\().d[1]
    CHECK_X1 (100+\n)
    .endr
    CHECK_ROUNDING
    ldr x0, [sp, #RESULT]
    RESTORE_CALLEE_SAVED
    ret
    .size dk_test_spin_all, . - dk_test_spin_all
