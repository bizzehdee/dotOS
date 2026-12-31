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

    .equ SAVE_SIZE, 224             /* ra, gp, tp, s0-s11, fs0-fs11, fcsr, rounded up to 16 */
    .equ SAVE_FCSR, 216

    /* fcsr with frm = RTZ (round toward zero) and the inexact flag set: not the reset value 0. */
    .equ TEST_FCSR, 0x21

    .text

/*
 * void dk_test_trap_roundtrip(TrapTestState* state): loads GprIn into ra, gp, t0-t2, s0, s1, a1-a7,
 * s2-s11 and t3-t6, in register-number order (a0 keeps state), and records tp's own value as its GprIn, FpIn into f0-f31 and TEST_FCSR into
 * fcsr, executes ebreak, then stores the same registers into GprOut, FpOut and ControlOut. Callee-saved
 * registers, gp, tp and fcsr are restored.
 */
    .global dk_test_trap_roundtrip
    .type dk_test_trap_roundtrip, @function
dk_test_trap_roundtrip:
    addi sp, sp, -SAVE_SIZE
    EACH sd, sp, 0, x1, x3, x4, x8, x9, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27
    EACH fsd, sp, 120, f8, f9, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27
    frcsr t0
    sd t0, SAVE_FCSR(sp)

    li t0, TEST_FCSR
    sd t0, STATE_CONTROL_IN(a0)
    fscsr t0
    EACH fld, a0, STATE_FP_IN, f0, f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f12, f13, f14, f15, f16, f17, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27, f28, f29, f30, f31
    EACH ld, a0, STATE_GPR_IN, x1, x3
    /* tp is the per-CPU pointer (#24), which the trap path reads and leaves alone: its expected value is
       what it holds now. */
    sd x4, STATE_GPR_IN + 16(a0)
    EACH ld, a0, STATE_GPR_IN + 24, x5, x6, x7, x8, x9, x11, x12, x13, x14, x15, x16, x17, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29, x30, x31

    ebreak

    EACH sd, a0, STATE_GPR_OUT, x1, x3, x4, x5, x6, x7, x8, x9, x11, x12, x13, x14, x15, x16, x17, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29, x30, x31
    EACH fsd, a0, STATE_FP_OUT, f0, f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f12, f13, f14, f15, f16, f17, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27, f28, f29, f30, f31
    frcsr t0
    sd t0, STATE_CONTROL_OUT(a0)
    li t0, 29
    sw t0, STATE_GPR_COUNT(a0)
    li t0, 256
    sw t0, STATE_FP_BYTES(a0)

    ld t0, SAVE_FCSR(sp)
    fscsr t0
    EACH fld, sp, 120, f8, f9, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27
    EACH ld, sp, 0, x1, x3, x4, x8, x9, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27
    addi sp, sp, SAVE_SIZE
    ret
    .size dk_test_trap_roundtrip, . - dk_test_trap_roundtrip

/*
 * void dk_test_trap_clobber(void): overwrites every register the psABI lets a callee change: t0-t6,
 * a0-a7 and every F register except fs0-fs11, which it restores; fcsr goes back to 0.
 */
    .global dk_test_trap_clobber
    .type dk_test_trap_clobber, @function
dk_test_trap_clobber:
    addi sp, sp, -96
    EACH fsd, sp, 0, f8, f9, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27
    li t0, -1
    WITH fmv.d.x, t0, f0, f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f12, f13, f14, f15, f16, f17, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27, f28, f29, f30, f31
    EACH fld, sp, 0, f8, f9, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27
    addi sp, sp, 96
    fscsr zero
    WITH li, -1, x5, x6, x7, x28, x29, x30, x31, x10, x11, x12, x13, x14, x15, x16, x17
    ret
    .size dk_test_trap_clobber, . - dk_test_trap_clobber

/* Return addresses are not signed here (#105): ulong dk_test_sign(ulong value) is 0, and the scenario never gets to
   dk_test_forge_return. */
    .global dk_test_sign
    .type dk_test_sign, @function
dk_test_sign:
    li a0, 0
    ret
    .size dk_test_sign, . - dk_test_sign

    .global dk_test_forge_return
    .type dk_test_forge_return, @function
dk_test_forge_return:
    unimp
    .size dk_test_forge_return, . - dk_test_forge_return
