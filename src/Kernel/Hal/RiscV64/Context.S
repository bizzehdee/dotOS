/*
 * riscv64 kernel-thread context switch (#23, docs/toolchain.md "Threads and context switch"). The switch
 * is an ordinary LP64D call, so it saves only what a call must preserve: ra, s0-s11, fs0-fs11, and fcsr
 * (which the psABI gives thread storage duration). Its frame, from the saved stack pointer up:
 *   +0 ra, +8 s0 ... +96 s11, +104 fs0 ... +192 fs11, +200 fcsr.
 * A new thread's first frame (dk_context_prepare) has the same layout, with ra = dk_thread_trampoline.
 * gp and tp are never saved: compiled code does not change them.
 */

#include "Macros.S"

    .equ SWITCH_FRAME, 208          /* a multiple of 16, so sp stays aligned */

    .text

/* void dk_context_switch(ulong* saveStackPointer, ulong next) */
    .global dk_context_switch
    .type dk_context_switch, @function
dk_context_switch:
    addi sp, sp, -SWITCH_FRAME
    EACH sd, sp, 0, ra, s0, s1, s2, s3, s4, s5, s6, s7, s8, s9, s10, s11
    EACH fsd, sp, 104, fs0, fs1, fs2, fs3, fs4, fs5, fs6, fs7, fs8, fs9, fs10, fs11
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
    EACH_DOWN fld, sp, 192, fs11, fs10, fs9, fs8, fs7, fs6, fs5, fs4, fs3, fs2, fs1, fs0
    EACH_DOWN ld, sp, 96, s11, s10, s9, s8, s7, s6, s5, s4, s3, s2, s1, s0, ra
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
