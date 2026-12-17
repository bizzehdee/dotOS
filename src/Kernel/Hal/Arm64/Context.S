/*
 * arm64 kernel-thread context switch (#23, docs/toolchain.md "Threads and context switch"). The switch is
 * an ordinary AAPCS64 call, so it saves only what a call must preserve: x19-x29, x30 (where it returns),
 * the low halves of v8-v15 (d8-d15) and FPCR. Its frame, from the saved stack pointer up:
 *   +0 x19 ... +72 x28, +80 x29, +88 x30, +96 d8 ... +152 d15, +160 FPCR, +168 unused.
 * A new thread's first frame (dk_context_prepare) has the same layout, with x30 = dk_thread_trampoline.
 */

    .equ SWITCH_FRAME, 176          /* a multiple of 16, so sp stays aligned */

    .text

/* void dk_context_switch(ulong* saveStackPointer, ulong next) */
    .global dk_context_switch
    .type dk_context_switch, @function
dk_context_switch:
    sub sp, sp, #SWITCH_FRAME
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
    mov x9, sp
    str x9, [x0]
    clrex                           /* no exclusive reservation carries into the next thread */
    mov sp, x1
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
    add sp, sp, #SWITCH_FRAME
    ret
    .size dk_context_switch, . - dk_context_switch

/* ulong dk_context_prepare(ulong stackTop): stackTop 16-byte aligned. Every saved register 0 (FPCR 0
   is the default: round to nearest, no traps), x30 = the trampoline. */
    .global dk_context_prepare
    .type dk_context_prepare, @function
dk_context_prepare:
    sub x0, x0, #SWITCH_FRAME
    mov x9, x0
    add x10, x0, #SWITCH_FRAME
1:  stp xzr, xzr, [x9], #16
    cmp x9, x10
    b.lo 1b
    adr x9, dk_thread_trampoline
    str x9, [x0, #88]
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
