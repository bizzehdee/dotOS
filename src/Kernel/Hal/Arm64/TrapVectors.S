/*
 * arm64 exception vectors (VBAR_EL1; at EL2 with VHE the name reaches VBAR_EL2). Each of the 16
 * entries reserves an Arm64TrapFrame on the current stack, saves x0 and x1, puts its own index in x0
 * and branches to the common path, which saves the rest, FP/SIMD included, and calls
 * dk_trap_dispatch(frame). If that returns, the common path restores everything and returns to the
 * interrupted code with eret.
 */

    .equ FRAME_SIZE, 832            /* Arm64TrapFrame: a multiple of 16, so sp stays aligned */
    .equ FRAME_SP,   248
    .equ FRAME_ELR,  256
    .equ FRAME_ESR,  272
    .equ FRAME_VECTOR, 288
    .equ FRAME_V,    304            /* 16-byte aligned: stp of q registers scales its offset by 16 */
    .equ FRAME_FPCR, 816
    .equ FRAME_FPSR, 824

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
    /* C# code uses the SIMD registers anywhere, so the trap's own C# must not lose them. */
    stp q0, q1, [sp, #FRAME_V + 0]
    stp q2, q3, [sp, #FRAME_V + 32]
    stp q4, q5, [sp, #FRAME_V + 64]
    stp q6, q7, [sp, #FRAME_V + 96]
    stp q8, q9, [sp, #FRAME_V + 128]
    stp q10, q11, [sp, #FRAME_V + 160]
    stp q12, q13, [sp, #FRAME_V + 192]
    stp q14, q15, [sp, #FRAME_V + 224]
    stp q16, q17, [sp, #FRAME_V + 256]
    stp q18, q19, [sp, #FRAME_V + 288]
    stp q20, q21, [sp, #FRAME_V + 320]
    stp q22, q23, [sp, #FRAME_V + 352]
    stp q24, q25, [sp, #FRAME_V + 384]
    stp q26, q27, [sp, #FRAME_V + 416]
    stp q28, q29, [sp, #FRAME_V + 448]
    stp q30, q31, [sp, #FRAME_V + 480]
    mrs x14, fpcr
    mrs x15, fpsr
    add x16, sp, #FRAME_FPCR        /* beyond the reach of stp's scaled offset */
    stp x14, x15, [x16]
    mov x0, sp                      /* Arm64TrapFrame* */
    bl dk_trap_dispatch

    /* A trap taken while handling this one overwrote ELR and SPSR; the frame holds this trap's. */
    ldp x10, x11, [sp, #FRAME_ELR]
    msr elr_el1, x10
    msr spsr_el1, x11
    add x16, sp, #FRAME_FPCR
    ldp x14, x15, [x16]
    msr fpcr, x14
    msr fpsr, x15
    ldp q0, q1, [sp, #FRAME_V + 0]
    ldp q2, q3, [sp, #FRAME_V + 32]
    ldp q4, q5, [sp, #FRAME_V + 64]
    ldp q6, q7, [sp, #FRAME_V + 96]
    ldp q8, q9, [sp, #FRAME_V + 128]
    ldp q10, q11, [sp, #FRAME_V + 160]
    ldp q12, q13, [sp, #FRAME_V + 192]
    ldp q14, q15, [sp, #FRAME_V + 224]
    ldp q16, q17, [sp, #FRAME_V + 256]
    ldp q18, q19, [sp, #FRAME_V + 288]
    ldp q20, q21, [sp, #FRAME_V + 320]
    ldp q22, q23, [sp, #FRAME_V + 352]
    ldp q24, q25, [sp, #FRAME_V + 384]
    ldp q26, q27, [sp, #FRAME_V + 416]
    ldp q28, q29, [sp, #FRAME_V + 448]
    ldp q30, q31, [sp, #FRAME_V + 480]
    ldp x0, x1, [sp, #0]
    ldp x2, x3, [sp, #16]
    ldp x4, x5, [sp, #32]
    ldp x6, x7, [sp, #48]
    ldp x8, x9, [sp, #64]
    ldp x10, x11, [sp, #80]
    ldp x12, x13, [sp, #96]
    ldp x14, x15, [sp, #112]
    ldp x16, x17, [sp, #128]
    ldp x18, x19, [sp, #144]
    ldp x20, x21, [sp, #160]
    ldp x22, x23, [sp, #176]
    ldp x24, x25, [sp, #192]
    ldp x26, x27, [sp, #208]
    ldp x28, x29, [sp, #224]
    ldr x30, [sp, #240]
    add sp, sp, #FRAME_SIZE
    eret
    .size dk_arm64_trap_common, . - dk_arm64_trap_common
