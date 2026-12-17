/*
 * Test routines for the threads and preempt scenarios (#23, Core/Boot/ThreadScenarios.cs). Each loads
 * registers with patterns derived from its argument, lets other threads run, and returns a mask that is
 * 0 when every register still holds its pattern.
 */

    .equ FRAME, 224                 /* s0, ra, s1-s11, fs0-fs11, fcsr, pattern, result */
    .equ PATTERN, 208
    .equ RESULT, 216

    .text

    /* Saves what this routine must preserve; s0 points at { caller's s0, ra }, RyuJIT's frame record. */
    .macro SAVE_CALLEE_SAVED
    addi sp, sp, -FRAME
    sd s0, 0(sp)
    sd ra, 8(sp)
    sd s1, 16(sp)
    sd s2, 24(sp)
    sd s3, 32(sp)
    sd s4, 40(sp)
    sd s5, 48(sp)
    sd s6, 56(sp)
    sd s7, 64(sp)
    sd s8, 72(sp)
    sd s9, 80(sp)
    sd s10, 88(sp)
    sd s11, 96(sp)
    fsd fs0, 104(sp)
    fsd fs1, 112(sp)
    fsd fs2, 120(sp)
    fsd fs3, 128(sp)
    fsd fs4, 136(sp)
    fsd fs5, 144(sp)
    fsd fs6, 152(sp)
    fsd fs7, 160(sp)
    fsd fs8, 168(sp)
    fsd fs9, 176(sp)
    fsd fs10, 184(sp)
    fsd fs11, 192(sp)
    frcsr t0
    sd t0, 200(sp)
    sd a0, PATTERN(sp)
    sd zero, RESULT(sp)
    mv s0, sp
    .endm

    .macro RESTORE_CALLEE_SAVED
    ld t0, 200(sp)
    fscsr t0
    fld fs11, 192(sp)
    fld fs10, 184(sp)
    fld fs9, 176(sp)
    fld fs8, 168(sp)
    fld fs7, 160(sp)
    fld fs6, 152(sp)
    fld fs5, 144(sp)
    fld fs4, 136(sp)
    fld fs3, 128(sp)
    fld fs2, 120(sp)
    fld fs1, 112(sp)
    fld fs0, 104(sp)
    ld s11, 96(sp)
    ld s10, 88(sp)
    ld s9, 80(sp)
    ld s8, 72(sp)
    ld s7, 64(sp)
    ld s6, 56(sp)
    ld s5, 48(sp)
    ld s4, 40(sp)
    ld s3, 32(sp)
    ld s2, 24(sp)
    ld s1, 16(sp)
    ld ra, 8(sp)
    ld s0, 0(sp)
    addi sp, sp, FRAME
    .endm

    /* frm = the pattern's low two bits. */
    .macro SET_ROUNDING
    andi t0, a0, 3
    fsrm t0
    .endm

    /* result |= reg ^ (pattern + n), with a1 and t0 as scratch. */
    .macro CHECK_GPR n, reg
    ld a1, PATTERN(sp)
    addi a1, a1, \n
    xor a1, a1, \reg
    ld t0, RESULT(sp)
    or t0, t0, a1
    sd t0, RESULT(sp)
    .endm

    /* result |= a1 ^ (pattern + n), with t0 as scratch. */
    .macro CHECK_A1 n
    ld t0, PATTERN(sp)
    addi t0, t0, \n
    xor a1, a1, t0
    ld t0, RESULT(sp)
    or t0, t0, a1
    sd t0, RESULT(sp)
    .endm

    .macro CHECK_ROUNDING
    frrm a1
    ld t0, PATTERN(sp)
    andi t0, t0, 3
    xor a1, a1, t0
    ld t0, RESULT(sp)
    or t0, t0, a1
    sd t0, RESULT(sp)
    .endm

    .macro SET_FROM_A0 n, reg
    addi \reg, a0, \n
    .endm

    .macro SET_FP_FROM_A0 n, reg
    addi t0, a0, \n
    fmv.d.x \reg, t0
    .endm

    /* result |= freg ^ (pattern + n). */
    .macro CHECK_FP n, reg
    fmv.x.d a1, \reg
    CHECK_A1 \n
    .endm

/* ulong dk_test_callee_saved(ulong pattern): s1-s11 = pattern + 1..11, fs0-fs11 = pattern + 20..31,
   frm = pattern's low two bits, then dk_test_yield() (a switch to another thread), then a check. Only
   what a call preserves is tested: it is what a voluntary switch must keep. */
    .global dk_test_callee_saved
    .type dk_test_callee_saved, @function
dk_test_callee_saved:
    SAVE_CALLEE_SAVED
    SET_ROUNDING
    .irp pair, "1,s1", "2,s2", "3,s3", "4,s4", "5,s5", "6,s6", "7,s7", "8,s8", "9,s9", "10,s10", "11,s11"
    SET_FROM_A0 \pair
    .endr
    .irp pair, "20,fs0", "21,fs1", "22,fs2", "23,fs3", "24,fs4", "25,fs5", "26,fs6", "27,fs7", "28,fs8", "29,fs9", "30,fs10", "31,fs11"
    SET_FP_FROM_A0 \pair
    .endr
    call dk_test_yield
    .irp pair, "1,s1", "2,s2", "3,s3", "4,s4", "5,s5", "6,s6", "7,s7", "8,s8", "9,s9", "10,s10", "11,s11"
    CHECK_GPR \pair
    .endr
    .irp pair, "20,fs0", "21,fs1", "22,fs2", "23,fs3", "24,fs4", "25,fs5", "26,fs6", "27,fs7", "28,fs8", "29,fs9", "30,fs10", "31,fs11"
    CHECK_FP \pair
    .endr
    CHECK_ROUNDING
    ld a0, RESULT(sp)
    RESTORE_CALLEE_SAVED
    ret
    .size dk_test_callee_saved, . - dk_test_callee_saved

/* ulong dk_test_spin_all(ulong pattern, ulong iterations): every register but sp, gp, tp, s0 (this
   frame's record) and the counter a1 = pattern + its number, f0-f31 = pattern + 100 + n, frm = pattern's
   low two bits; then a loop of `iterations` that never yields, during which the tick preempts it; then a
   check. A preemption keeps all of this in the trap frame on the thread's own stack. */
    .global dk_test_spin_all
    .type dk_test_spin_all, @function
dk_test_spin_all:
    SAVE_CALLEE_SAVED
    SET_ROUNDING
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31
    addi t0, a0, 100 + \n
    fmv.d.x f\n, t0
    .endr
    .irp n, 1,5,6,7,9,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31
    addi x\n, a0, \n
    .endr
    addi a0, a0, 10
1:  addi a1, a1, -1
    bnez a1, 1b
    /* t0 (x5) first, before it serves as scratch: result = t0 ^ (pattern + 5). */
    ld a1, PATTERN(sp)
    addi a1, a1, 5
    xor a1, a1, t0
    sd a1, RESULT(sp)
    .irp n, 1,6,7,9,10,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31
    CHECK_GPR \n, x\n
    .endr
    .irp n, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31
    fmv.x.d a1, f\n
    CHECK_A1 (100+\n)
    .endr
    CHECK_ROUNDING
    ld a0, RESULT(sp)
    RESTORE_CALLEE_SAVED
    ret
    .size dk_test_spin_all, . - dk_test_spin_all
