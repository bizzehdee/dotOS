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
    sd x1, 0(sp)
    sd x3, 8(sp)
    sd x4, 16(sp)
    sd x8, 24(sp)
    sd x9, 32(sp)
    sd x18, 40(sp)
    sd x19, 48(sp)
    sd x20, 56(sp)
    sd x21, 64(sp)
    sd x22, 72(sp)
    sd x23, 80(sp)
    sd x24, 88(sp)
    sd x25, 96(sp)
    sd x26, 104(sp)
    sd x27, 112(sp)
    fsd f8, 120(sp)
    fsd f9, 128(sp)
    fsd f18, 136(sp)
    fsd f19, 144(sp)
    fsd f20, 152(sp)
    fsd f21, 160(sp)
    fsd f22, 168(sp)
    fsd f23, 176(sp)
    fsd f24, 184(sp)
    fsd f25, 192(sp)
    fsd f26, 200(sp)
    fsd f27, 208(sp)
    frcsr t0
    sd t0, SAVE_FCSR(sp)

    li t0, TEST_FCSR
    sd t0, STATE_CONTROL_IN(a0)
    fscsr t0
    fld f0, STATE_FP_IN + 0(a0)
    fld f1, STATE_FP_IN + 8(a0)
    fld f2, STATE_FP_IN + 16(a0)
    fld f3, STATE_FP_IN + 24(a0)
    fld f4, STATE_FP_IN + 32(a0)
    fld f5, STATE_FP_IN + 40(a0)
    fld f6, STATE_FP_IN + 48(a0)
    fld f7, STATE_FP_IN + 56(a0)
    fld f8, STATE_FP_IN + 64(a0)
    fld f9, STATE_FP_IN + 72(a0)
    fld f10, STATE_FP_IN + 80(a0)
    fld f11, STATE_FP_IN + 88(a0)
    fld f12, STATE_FP_IN + 96(a0)
    fld f13, STATE_FP_IN + 104(a0)
    fld f14, STATE_FP_IN + 112(a0)
    fld f15, STATE_FP_IN + 120(a0)
    fld f16, STATE_FP_IN + 128(a0)
    fld f17, STATE_FP_IN + 136(a0)
    fld f18, STATE_FP_IN + 144(a0)
    fld f19, STATE_FP_IN + 152(a0)
    fld f20, STATE_FP_IN + 160(a0)
    fld f21, STATE_FP_IN + 168(a0)
    fld f22, STATE_FP_IN + 176(a0)
    fld f23, STATE_FP_IN + 184(a0)
    fld f24, STATE_FP_IN + 192(a0)
    fld f25, STATE_FP_IN + 200(a0)
    fld f26, STATE_FP_IN + 208(a0)
    fld f27, STATE_FP_IN + 216(a0)
    fld f28, STATE_FP_IN + 224(a0)
    fld f29, STATE_FP_IN + 232(a0)
    fld f30, STATE_FP_IN + 240(a0)
    fld f31, STATE_FP_IN + 248(a0)
    ld x1, STATE_GPR_IN + 0(a0)
    ld x3, STATE_GPR_IN + 8(a0)
    /* tp is the per-CPU pointer (#24), which the trap path reads and leaves alone: its expected value is
       what it holds now. */
    sd x4, STATE_GPR_IN + 16(a0)
    ld x5, STATE_GPR_IN + 24(a0)
    ld x6, STATE_GPR_IN + 32(a0)
    ld x7, STATE_GPR_IN + 40(a0)
    ld x8, STATE_GPR_IN + 48(a0)
    ld x9, STATE_GPR_IN + 56(a0)
    ld x11, STATE_GPR_IN + 64(a0)
    ld x12, STATE_GPR_IN + 72(a0)
    ld x13, STATE_GPR_IN + 80(a0)
    ld x14, STATE_GPR_IN + 88(a0)
    ld x15, STATE_GPR_IN + 96(a0)
    ld x16, STATE_GPR_IN + 104(a0)
    ld x17, STATE_GPR_IN + 112(a0)
    ld x18, STATE_GPR_IN + 120(a0)
    ld x19, STATE_GPR_IN + 128(a0)
    ld x20, STATE_GPR_IN + 136(a0)
    ld x21, STATE_GPR_IN + 144(a0)
    ld x22, STATE_GPR_IN + 152(a0)
    ld x23, STATE_GPR_IN + 160(a0)
    ld x24, STATE_GPR_IN + 168(a0)
    ld x25, STATE_GPR_IN + 176(a0)
    ld x26, STATE_GPR_IN + 184(a0)
    ld x27, STATE_GPR_IN + 192(a0)
    ld x28, STATE_GPR_IN + 200(a0)
    ld x29, STATE_GPR_IN + 208(a0)
    ld x30, STATE_GPR_IN + 216(a0)
    ld x31, STATE_GPR_IN + 224(a0)

    ebreak

    sd x1, STATE_GPR_OUT + 0(a0)
    sd x3, STATE_GPR_OUT + 8(a0)
    sd x4, STATE_GPR_OUT + 16(a0)
    sd x5, STATE_GPR_OUT + 24(a0)
    sd x6, STATE_GPR_OUT + 32(a0)
    sd x7, STATE_GPR_OUT + 40(a0)
    sd x8, STATE_GPR_OUT + 48(a0)
    sd x9, STATE_GPR_OUT + 56(a0)
    sd x11, STATE_GPR_OUT + 64(a0)
    sd x12, STATE_GPR_OUT + 72(a0)
    sd x13, STATE_GPR_OUT + 80(a0)
    sd x14, STATE_GPR_OUT + 88(a0)
    sd x15, STATE_GPR_OUT + 96(a0)
    sd x16, STATE_GPR_OUT + 104(a0)
    sd x17, STATE_GPR_OUT + 112(a0)
    sd x18, STATE_GPR_OUT + 120(a0)
    sd x19, STATE_GPR_OUT + 128(a0)
    sd x20, STATE_GPR_OUT + 136(a0)
    sd x21, STATE_GPR_OUT + 144(a0)
    sd x22, STATE_GPR_OUT + 152(a0)
    sd x23, STATE_GPR_OUT + 160(a0)
    sd x24, STATE_GPR_OUT + 168(a0)
    sd x25, STATE_GPR_OUT + 176(a0)
    sd x26, STATE_GPR_OUT + 184(a0)
    sd x27, STATE_GPR_OUT + 192(a0)
    sd x28, STATE_GPR_OUT + 200(a0)
    sd x29, STATE_GPR_OUT + 208(a0)
    sd x30, STATE_GPR_OUT + 216(a0)
    sd x31, STATE_GPR_OUT + 224(a0)
    fsd f0, STATE_FP_OUT + 0(a0)
    fsd f1, STATE_FP_OUT + 8(a0)
    fsd f2, STATE_FP_OUT + 16(a0)
    fsd f3, STATE_FP_OUT + 24(a0)
    fsd f4, STATE_FP_OUT + 32(a0)
    fsd f5, STATE_FP_OUT + 40(a0)
    fsd f6, STATE_FP_OUT + 48(a0)
    fsd f7, STATE_FP_OUT + 56(a0)
    fsd f8, STATE_FP_OUT + 64(a0)
    fsd f9, STATE_FP_OUT + 72(a0)
    fsd f10, STATE_FP_OUT + 80(a0)
    fsd f11, STATE_FP_OUT + 88(a0)
    fsd f12, STATE_FP_OUT + 96(a0)
    fsd f13, STATE_FP_OUT + 104(a0)
    fsd f14, STATE_FP_OUT + 112(a0)
    fsd f15, STATE_FP_OUT + 120(a0)
    fsd f16, STATE_FP_OUT + 128(a0)
    fsd f17, STATE_FP_OUT + 136(a0)
    fsd f18, STATE_FP_OUT + 144(a0)
    fsd f19, STATE_FP_OUT + 152(a0)
    fsd f20, STATE_FP_OUT + 160(a0)
    fsd f21, STATE_FP_OUT + 168(a0)
    fsd f22, STATE_FP_OUT + 176(a0)
    fsd f23, STATE_FP_OUT + 184(a0)
    fsd f24, STATE_FP_OUT + 192(a0)
    fsd f25, STATE_FP_OUT + 200(a0)
    fsd f26, STATE_FP_OUT + 208(a0)
    fsd f27, STATE_FP_OUT + 216(a0)
    fsd f28, STATE_FP_OUT + 224(a0)
    fsd f29, STATE_FP_OUT + 232(a0)
    fsd f30, STATE_FP_OUT + 240(a0)
    fsd f31, STATE_FP_OUT + 248(a0)
    frcsr t0
    sd t0, STATE_CONTROL_OUT(a0)
    li t0, 29
    sw t0, STATE_GPR_COUNT(a0)
    li t0, 256
    sw t0, STATE_FP_BYTES(a0)

    ld t0, SAVE_FCSR(sp)
    fscsr t0
    fld f8, 120(sp)
    fld f9, 128(sp)
    fld f18, 136(sp)
    fld f19, 144(sp)
    fld f20, 152(sp)
    fld f21, 160(sp)
    fld f22, 168(sp)
    fld f23, 176(sp)
    fld f24, 184(sp)
    fld f25, 192(sp)
    fld f26, 200(sp)
    fld f27, 208(sp)
    ld x1, 0(sp)
    ld x3, 8(sp)
    ld x4, 16(sp)
    ld x8, 24(sp)
    ld x9, 32(sp)
    ld x18, 40(sp)
    ld x19, 48(sp)
    ld x20, 56(sp)
    ld x21, 64(sp)
    ld x22, 72(sp)
    ld x23, 80(sp)
    ld x24, 88(sp)
    ld x25, 96(sp)
    ld x26, 104(sp)
    ld x27, 112(sp)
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
    fsd f8, 0(sp)
    fsd f9, 8(sp)
    fsd f18, 16(sp)
    fsd f19, 24(sp)
    fsd f20, 32(sp)
    fsd f21, 40(sp)
    fsd f22, 48(sp)
    fsd f23, 56(sp)
    fsd f24, 64(sp)
    fsd f25, 72(sp)
    fsd f26, 80(sp)
    fsd f27, 88(sp)
    li t0, -1
    fmv.d.x f0, t0
    fmv.d.x f1, t0
    fmv.d.x f2, t0
    fmv.d.x f3, t0
    fmv.d.x f4, t0
    fmv.d.x f5, t0
    fmv.d.x f6, t0
    fmv.d.x f7, t0
    fmv.d.x f8, t0
    fmv.d.x f9, t0
    fmv.d.x f10, t0
    fmv.d.x f11, t0
    fmv.d.x f12, t0
    fmv.d.x f13, t0
    fmv.d.x f14, t0
    fmv.d.x f15, t0
    fmv.d.x f16, t0
    fmv.d.x f17, t0
    fmv.d.x f18, t0
    fmv.d.x f19, t0
    fmv.d.x f20, t0
    fmv.d.x f21, t0
    fmv.d.x f22, t0
    fmv.d.x f23, t0
    fmv.d.x f24, t0
    fmv.d.x f25, t0
    fmv.d.x f26, t0
    fmv.d.x f27, t0
    fmv.d.x f28, t0
    fmv.d.x f29, t0
    fmv.d.x f30, t0
    fmv.d.x f31, t0
    fld f8, 0(sp)
    fld f9, 8(sp)
    fld f18, 16(sp)
    fld f19, 24(sp)
    fld f20, 32(sp)
    fld f21, 40(sp)
    fld f22, 48(sp)
    fld f23, 56(sp)
    fld f24, 64(sp)
    fld f25, 72(sp)
    fld f26, 80(sp)
    fld f27, 88(sp)
    addi sp, sp, 96
    fscsr zero
    li x5, -1
    li x6, -1
    li x7, -1
    li x28, -1
    li x29, -1
    li x30, -1
    li x31, -1
    li x10, -1
    li x11, -1
    li x12, -1
    li x13, -1
    li x14, -1
    li x15, -1
    li x16, -1
    li x17, -1
    ret
    .size dk_test_trap_clobber, . - dk_test_trap_clobber
