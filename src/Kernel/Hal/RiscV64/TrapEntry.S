/*
 * riscv64 trap entry (stvec, direct mode). Every exception and interrupt taken to S-mode lands here.
 * It reserves a RiscV64TrapFrame on the current stack, saves x1-x31 (x2 as the stack pointer before the
 * trap), sepc, sstatus, scause and stval, and calls dk_trap_dispatch(frame). Every M1 trap is fatal, so
 * nothing returns; resumable traps arrive with M4. stvec ignores the address's low two bits, which hold
 * the mode, so the entry must be 4-byte aligned: with compressed instructions a label can sit on any
 * even address.
 */

    .equ FRAME_SIZE, 288            /* 36 doublewords, keeping sp 16-byte aligned */
    .equ FRAME_SEPC, 256
    .equ FRAME_SSTATUS, 264
    .equ FRAME_SCAUSE, 272
    .equ FRAME_STVAL, 280

    .text
    .balign 4
    .global dk_riscv64_trap_entry
    .type dk_riscv64_trap_entry, @function
dk_riscv64_trap_entry:
    addi sp, sp, -FRAME_SIZE
    /* X[0] holds x0's slot so that X[n] is register n. */
    sd zero, 0(sp)
    sd x1, 8(sp)
    sd x3, 24(sp)
    sd x4, 32(sp)
    sd x5, 40(sp)
    sd x6, 48(sp)
    sd x7, 56(sp)
    sd x8, 64(sp)
    sd x9, 72(sp)
    sd x10, 80(sp)
    sd x11, 88(sp)
    sd x12, 96(sp)
    sd x13, 104(sp)
    sd x14, 112(sp)
    sd x15, 120(sp)
    sd x16, 128(sp)
    sd x17, 136(sp)
    sd x18, 144(sp)
    sd x19, 152(sp)
    sd x20, 160(sp)
    sd x21, 168(sp)
    sd x22, 176(sp)
    sd x23, 184(sp)
    sd x24, 192(sp)
    sd x25, 200(sp)
    sd x26, 208(sp)
    sd x27, 216(sp)
    sd x28, 224(sp)
    sd x29, 232(sp)
    sd x30, 240(sp)
    sd x31, 248(sp)
    addi t0, sp, FRAME_SIZE         /* sp when the trap was taken */
    sd t0, 16(sp)
    csrr t0, sepc
    sd t0, FRAME_SEPC(sp)
    csrr t0, sstatus
    sd t0, FRAME_SSTATUS(sp)
    csrr t0, scause
    sd t0, FRAME_SCAUSE(sp)
    csrr t0, stval
    sd t0, FRAME_STVAL(sp)
    mv a0, sp                       /* RiscV64TrapFrame* */
    call dk_trap_dispatch
1:  wfi
    j 1b
    .size dk_riscv64_trap_entry, . - dk_riscv64_trap_entry
