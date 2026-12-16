/*
 * arm64 exception vectors (VBAR_EL1; at EL2 with VHE the name reaches VBAR_EL2). Each of the 16
 * entries reserves an Arm64TrapFrame on the current stack, saves x0 and x1, puts its own index in x0
 * and branches to the common path, which saves the rest and calls dk_trap_dispatch(frame). Every M1
 * trap is fatal, so nothing returns; resumable traps arrive with M4.
 */

    .equ FRAME_SIZE, 304            /* 37 quadwords rounded up to keep sp 16-byte aligned */
    .equ FRAME_SP,   248
    .equ FRAME_ELR,  256
    .equ FRAME_ESR,  272
    .equ FRAME_VECTOR, 288

    .macro VECTOR index
    .balign 0x80
    sub sp, sp, #FRAME_SIZE
    stp x0, x1, [sp, #0]
    mov x0, #\index
    b dk_arm64_trap_common
    .endm

    .text
    .balign 2048
    .global dk_arm64_vectors
dk_arm64_vectors:
    /* Index 0-3: current EL with SP_EL0; 4-7: current EL with SP_ELx; 8-11: lower EL, AArch64;
       12-15: lower EL, AArch32. Within each group: synchronous, IRQ, FIQ, SError. */
    .irp index, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15
    VECTOR \index
    .endr
    .size dk_arm64_vectors, . - dk_arm64_vectors

    .type dk_arm64_trap_common, @function
dk_arm64_trap_common:
    stp x2, x3, [sp, #16]
    stp x4, x5, [sp, #32]
    stp x6, x7, [sp, #48]
    stp x8, x9, [sp, #64]
    stp x10, x11, [sp, #80]
    stp x12, x13, [sp, #96]
    stp x14, x15, [sp, #112]
    stp x16, x17, [sp, #128]
    stp x18, x19, [sp, #144]
    stp x20, x21, [sp, #160]
    stp x22, x23, [sp, #176]
    stp x24, x25, [sp, #192]
    stp x26, x27, [sp, #208]
    stp x28, x29, [sp, #224]
    add x9, sp, #FRAME_SIZE         /* sp when the exception was taken */
    stp x30, x9, [sp, #240]
    mrs x10, elr_el1
    mrs x11, spsr_el1
    stp x10, x11, [sp, #FRAME_ELR]
    mrs x12, esr_el1
    mrs x13, far_el1
    stp x12, x13, [sp, #FRAME_ESR]
    str x0, [sp, #FRAME_VECTOR]
    mov x0, sp                      /* Arm64TrapFrame* */
    bl dk_trap_dispatch
1:  wfi
    b 1b
    .size dk_arm64_trap_common, . - dk_arm64_trap_common
