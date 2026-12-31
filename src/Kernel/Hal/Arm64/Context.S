/*
 * arm64 kernel-thread context switch (#23, wiki page Threads-and-processors). The switch is
 * an ordinary AAPCS64 call, so it saves only what a call must preserve: x19-x29, x30 (where it returns),
 * the low halves of v8-v15 (d8-d15) and FPCR. Its frame, from the saved stack pointer up:
 *   +0 x19 ... +72 x28, +80 x29, +88 x30, +96 d8 ... +152 d15, +160 FPCR, +168 unused.
 * A new thread's first frame (dk_context_prepare) has the same layout, with x30 = dk_thread_trampoline.
 */

#include "Macros.S"

    .equ SWITCH_FRAME, 176          /* a multiple of 16, so sp stays aligned */

    .text

/* void dk_context_switch(ulong* saveStackPointer, ulong next) */
    .global dk_context_switch
    .type dk_context_switch, @function
dk_context_switch:
    SIGN_RETURN
    sub sp, sp, #SWITCH_FRAME
    PAIRS stp, sp, 0, 16, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29, x30, d8, d9, d10, d11, d12, d13, d14, d15
    mrs x9, fpcr
    str x9, [sp, #160]
    mov x9, sp
    str x9, [x0]
    clrex                           /* no exclusive reservation carries into the next thread */
    mov sp, x1
    ldr x9, [sp, #160]
    msr fpcr, x9
    PAIRS ldp, sp, 144, -16, d14, d15, d12, d13, d10, d11, d8, d9, x29, x30, x27, x28, x25, x26, x23, x24, x21, x22, x19, x20
    add sp, sp, #SWITCH_FRAME
    CHECK_RETURN
    ret
    .size dk_context_switch, . - dk_context_switch

/* ulong dk_context_prepare(ulong stackTop): stackTop 16-byte aligned. Every saved register 0 (FPCR 0
   is the default: round to nearest, no traps), x30 = the trampoline. After dk_arm64_start_signing. */
    .global dk_context_prepare
    .type dk_context_prepare, @function
dk_context_prepare:
    sub x0, x0, #SWITCH_FRAME
    mov x9, x0
    add x10, x0, #SWITCH_FRAME
1:  stp xzr, xzr, [x9], #16
    cmp x9, x10
    b.lo 1b
    adr x17, dk_thread_trampoline
    mov x16, x10                    /* sp when the switch returns there */
    hint #8                         /* pacia1716: x17, signed as the switch will check it */
    str x17, [x0, #88]
    ret
    .size dk_context_prepare, . - dk_context_prepare

/* Where a new thread's first switch returns: x29 = 0 ends every frame-record walk here. */
    .global dk_thread_trampoline
    .type dk_thread_trampoline, @function
dk_thread_trampoline:
    mov x29, xzr
    mov x30, xzr
    bl dk_thread_entry
    udf #0
    .size dk_thread_trampoline, . - dk_thread_trampoline
