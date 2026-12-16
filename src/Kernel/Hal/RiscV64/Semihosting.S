/*
 * RISC-V semihosting (riscv-semihosting 1.0, "Binary Interface"): the operation in a0 and its argument
 * in a1, then three 32-bit instructions QEMU recognises as one call. QEMU handles it only when started
 * with -semihosting; on hardware without a debugger the ebreak is an ordinary breakpoint exception.
 */

    .equ SYS_EXIT, 0x18
    .equ ADP_STOPPED_APPLICATION_EXIT, 0x20026

    .text

/* void dk_semihosting_exit(uint status): QEMU exits with `status`. Never returns. */
    .global dk_semihosting_exit
    .type dk_semihosting_exit, @function
dk_semihosting_exit:
    /* SYS_EXIT on a 64-bit target takes a pointer to { reason, subcode }. */
    addi sp, sp, -16
    li t0, ADP_STOPPED_APPLICATION_EXIT
    sd t0, 0(sp)
    slli a0, a0, 32
    srli a0, a0, 32
    sd a0, 8(sp)
    mv a1, sp
    li a0, SYS_EXIT
    /* The sequence must be uncompressed and must not cross a page, so it starts 16-byte aligned. */
    .option push
    .option norvc
    .balign 16
    slli x0, x0, 0x1f
    ebreak
    srai x0, x0, 7
    .option pop
1:  wfi
    j 1b
    .size dk_semihosting_exit, . - dk_semihosting_exit
