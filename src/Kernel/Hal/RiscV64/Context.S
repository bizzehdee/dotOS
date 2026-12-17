/*
 * riscv64 kernel-thread context switch (#23, docs/toolchain.md "Threads and context switch"). The switch
 * is an ordinary LP64D call, so it saves only what a call must preserve: ra, s0-s11, fs0-fs11, and fcsr
 * (which the psABI gives thread storage duration). Its frame, from the saved stack pointer up:
 *   +0 ra, +8 s0 ... +96 s11, +104 fs0 ... +192 fs11, +200 fcsr.
 * A new thread's first frame (dk_context_prepare) has the same layout, with ra = dk_thread_trampoline.
 * gp and tp are never saved: compiled code does not change them.
 */

    .equ SWITCH_FRAME, 208          /* a multiple of 16, so sp stays aligned */

    .text

/* void dk_context_switch(ulong* saveStackPointer, ulong next) */
    .global dk_context_switch
    .type dk_context_switch, @function
dk_context_switch:
    addi sp, sp, -SWITCH_FRAME
    sd ra, 0(sp)
    sd s0, 8(sp)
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
    sd sp, 0(a0)
    /* Drop any LR reservation, so an SC in the next thread cannot succeed on this one's (A extension,
       "a preemptive context switch should execute an SC to a scratch word"). */
    lla t0, dk_reservation_scratch
    sc.d zero, zero, (t0)
    mv sp, a1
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
    ld s0, 8(sp)
    ld ra, 0(sp)
    addi sp, sp, SWITCH_FRAME
    ret
    .size dk_context_switch, . - dk_context_switch

/* ulong dk_context_prepare(ulong stackTop): stackTop 16-byte aligned. Every saved register 0 (fcsr 0:
   round to nearest, no flags), ra = the trampoline. */
    .global dk_context_prepare
    .type dk_context_prepare, @function
dk_context_prepare:
    addi a0, a0, -SWITCH_FRAME
    mv t0, a0
    addi t1, a0, SWITCH_FRAME
1:  sd zero, 0(t0)
    addi t0, t0, 8
    bltu t0, t1, 1b
    lla t0, dk_thread_trampoline
    sd t0, 0(a0)
    ret
    .size dk_context_prepare, . - dk_context_prepare

/* Where a new thread's first switch returns: s0 = 0 ends every frame-record walk here. */
    .global dk_thread_trampoline
    .type dk_thread_trampoline, @function
dk_thread_trampoline:
    li s0, 0
    call dk_thread_entry
    unimp
    .size dk_thread_trampoline, . - dk_thread_trampoline

    .bss
    .balign 8
dk_reservation_scratch:
    .skip 8
