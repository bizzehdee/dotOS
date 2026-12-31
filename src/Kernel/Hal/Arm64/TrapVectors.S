/*
 * arm64 exception vectors (VBAR_EL1; at EL2 with VHE the name reaches VBAR_EL2). Each of the 16
 * entries reserves an Arm64TrapFrame on the current stack (after checking that it lies inside a kernel
 * stack, not in the guard below one), saves x0 and x1, puts its own index in x0
 * and branches to the common path, which saves the rest, FP/SIMD included, and calls
 * dk_trap_dispatch(frame). If that returns, the common path restores everything and returns to the
 * interrupted code with eret.
 */

#include "Macros.S"

    .equ FRAME_SIZE, 832            /* Arm64TrapFrame: a multiple of 16, so sp stays aligned */
    .equ FRAME_SP,   248            /* the interrupted sp: SP_EL1's for the kernel, SP_EL0 for user mode */
    .equ FRAME_SPSR, 264
    .equ FRAME_ELR,  256
    .equ FRAME_ESR,  272
    .equ FRAME_VECTOR, 288
    .equ FRAME_V,    304            /* 16-byte aligned: stp of q registers scales its offset by 16 */
    .equ FRAME_FPCR, 816
    .equ FRAME_FPSR, 824
    .equ LOCAL_BRANCH_CALL, 104     /* CpuLocal.Hal[1] */
    .equ LOCAL_PROGRAM_KEY, 112     /* CpuLocal.Hal[2] and [3] */

    /* Every kernel stack lies where address bit 14 is 1, above a 16 KiB guard where it is 0
       (Core/Mm/KernelStackLayout.cs, Hal/Common/BootStack.S). */
    .equ STACK_SHIFT, 14

    /* Before storing anything, each entry checks that the frame it reserves is still inside a stack: an
       overflowing thread's next store would fault into its guard, and that fault would push another frame
       lower, and so on into whatever memory lies below. With no free register, sp and x0 are exchanged
       through arithmetic, as Linux's arm64 entry does. */
    .macro VECTOR index
    .balign 0x80
    sub sp, sp, #FRAME_SIZE
    add sp, sp, x0                  /* sp = frame + x0 */
    sub x0, sp, x0                  /* x0 = frame */
    tbz x0, #STACK_SHIFT, dk_arm64_stack_overflow
    sub x0, sp, x0                  /* x0 = x0 again */
    sub sp, sp, x0                  /* sp = frame */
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

/* The frame would have landed in a guard: x0 holds its address, sp that plus the interrupted x0. Nothing
   was saved, so the report runs on this CPU's emergency stack and never returns. TPIDR_EL0 holds the address
   meanwhile: it is the interrupted thread's user TLS register (#29), but only a kernel-mode trap can overflow,
   and the report stops the machine. */
    .type dk_arm64_stack_overflow, @function
dk_arm64_stack_overflow:
    msr tpidr_el0, x0
    mrs x0, tpidr_el1               /* this CPU's CpuLocal: its emergency stack is at offset 16 */
    cbz x0, 1f
    ldr x0, [x0, #16]
    cbnz x0, 2f
1:  adrp x0, dk_emergency_stack_top /* before per-CPU data exists: the boot CPU's, in .bss */
    add x0, x0, :lo12:dk_emergency_stack_top
2:  mov sp, x0
    mrs x0, tpidr_el0
    mrs x1, elr_el1
    mrs x2, far_el1
    mov x29, xzr
    mov x30, xzr
    bl dk_kernel_stack_overflow
    udf #0
    .size dk_arm64_stack_overflow, . - dk_arm64_stack_overflow

/* int dk_kernel_stack_shift(void): the bit the entry tests, for the kernel's check that its stacks agree. */
    .global dk_kernel_stack_shift
    .type dk_kernel_stack_shift, @function
dk_kernel_stack_shift:
    mov x0, #STACK_SHIFT
    ret
    .size dk_kernel_stack_shift, . - dk_kernel_stack_shift

    .type dk_arm64_trap_common, @function
dk_arm64_trap_common:
    PAIRS stp, sp, 16, 16, x2, x3, x4, x5, x6, x7, x8, x9, x10, x11, x12, x13, x14, x15, x16, x17, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29
    add x9, sp, #FRAME_SIZE         /* sp when the exception was taken */
    cmp x0, #8                      /* from a lower EL (index 8-15): the user's sp is SP_EL0 (#29) */
    b.lo 1f
    mrs x9, sp_el0
1:  stp x30, x9, [sp, #240]
    mrs x10, elr_el1
    mrs x11, spsr_el1
    stp x10, x11, [sp, #FRAME_ELR]
    mrs x12, esr_el1
    mrs x13, far_el1
    stp x12, x13, [sp, #FRAME_ESR]
    str x0, [sp, #FRAME_VECTOR]
    /* C# code uses the SIMD registers anywhere, so the trap's own C# must not lose them. */
    PAIRS stp, sp, FRAME_V, 32, q0, q1, q2, q3, q4, q5, q6, q7, q8, q9, q10, q11, q12, q13, q14, q15, q16, q17, q18, q19, q20, q21, q22, q23, q24, q25, q26, q27, q28, q29, q30, q31
    mrs x14, fpcr
    mrs x15, fpsr
    add x16, sp, #FRAME_FPCR        /* beyond the reach of stp's scaled offset */
    stp x14, x15, [x16]

    ldr x9, [sp, #FRAME_VECTOR]
    cmp x9, #8
    b.lo 3f
    /* From user mode: the kernel's key for return addresses, where it signs them (#105). */
    adrp x9, dk_arm64_return_key
    add x9, x9, :lo12:dk_arm64_return_key
    ldp x10, x11, [x9]
    cbz x10, 1f
    WRITE_KEY x10, x11
    isb
    /* And on a CPU whose firmware clears the branch predictors: before any indirect branch of the kernel's (#113). */
1:  mrs x9, tpidr_el1
    ldr x0, [x9, #LOCAL_BRANCH_CALL]
    cbz x0, 3f
    bl dk_arm64_clear_branches
3:  mov x0, sp                      /* Arm64TrapFrame* */
    bl dk_trap_dispatch

    /* sp: the frame. A trap taken while handling this one overwrote ELR and SPSR; the frame holds this trap's. */
dk_arm64_trap_exit:
    ldp x10, x11, [sp, #FRAME_ELR]
    msr elr_el1, x10
    msr spsr_el1, x11
    tst x11, #0xc                   /* SPSR.M[3:2] = 0: returning to EL0, whose sp is SP_EL0 */
    b.ne 2f
    ldr x12, [sp, #FRAME_SP]
    msr sp_el0, x12
    /* The program's key (#105). Nothing below here signs or checks, and eret synchronises. */
    adrp x9, dk_arm64_return_key
    ldr x9, [x9, :lo12:dk_arm64_return_key]
    cbz x9, 2f
    mrs x9, tpidr_el1
    ldp x12, x13, [x9, #LOCAL_PROGRAM_KEY]
    WRITE_KEY x12, x13
2:
    add x16, sp, #FRAME_FPCR
    ldp x14, x15, [x16]
    msr fpcr, x14
    msr fpsr, x15
    PAIRS ldp, sp, FRAME_V, 32, q0, q1, q2, q3, q4, q5, q6, q7, q8, q9, q10, q11, q12, q13, q14, q15, q16, q17, q18, q19, q20, q21, q22, q23, q24, q25, q26, q27, q28, q29, q30, q31
    PAIRS ldp, sp, 0, 16, x0, x1, x2, x3, x4, x5, x6, x7, x8, x9, x10, x11, x12, x13, x14, x15, x16, x17, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29
    ldr x30, [sp, #240]
    add sp, sp, #FRAME_SIZE
    eret
    .size dk_arm64_trap_common, . - dk_arm64_trap_common

/* void dk_arm64_enter_user(Arm64TrapFrame* frame, ulong destination): enters user mode for the first time (#29)
   through the trap exit. The frame, built by the caller in its own stack frame, is copied to `destination`, at the
   top of the thread's kernel stack, from the highest word down (memmove's order for a destination above the
   source, since the caller's frames may lie there), with no stack in use until it is done. SP_EL1 is then the
   stack's top while the thread runs in user mode, where its traps build their frames. Interrupts masked. */
    .global dk_arm64_enter_user
    .type dk_arm64_enter_user, @function
dk_arm64_enter_user:
    mov x9, #FRAME_SIZE
1:  sub x9, x9, #8
    ldr x10, [x0, x9]
    str x10, [x1, x9]
    cbnz x9, 1b
    mov sp, x1
    b dk_arm64_trap_exit
    .size dk_arm64_enter_user, . - dk_arm64_enter_user
