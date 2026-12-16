/*
 * AArch64 semihosting: HLT #0xF000 with the operation in w0 and its argument in x1. QEMU handles it
 * only when started with -semihosting; on hardware without a debugger it would raise an exception.
 */

    .equ SYS_EXIT, 0x18
    .equ ADP_STOPPED_APPLICATION_EXIT, 0x20026

    .text

/* void dk_semihosting_exit(uint status): QEMU exits with `status`. Never returns. */
    .global dk_semihosting_exit
    .type dk_semihosting_exit, @function
dk_semihosting_exit:
    /* SYS_EXIT on AArch64 takes a pointer to { reason, subcode }. */
    sub sp, sp, #16
    ldr x9, =ADP_STOPPED_APPLICATION_EXIT
    str x9, [sp]
    mov w9, w0
    str x9, [sp, #8]
    mov x1, sp
    mov w0, #SYS_EXIT
    hlt #0xf000
1:  wfi
    b 1b
    .size dk_semihosting_exit, . - dk_semihosting_exit
    .ltorg
