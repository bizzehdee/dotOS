/*
 * riscv64 trap entry (stvec, direct mode). Every exception and interrupt taken to S-mode lands here.
 * It reserves a RiscV64TrapFrame on the current stack, saves x1-x31 (x2 as the stack pointer before the
 * trap), sepc, sstatus, scause, stval, f0-f31 and fcsr, and calls dk_trap_dispatch(frame). If that
 * returns, it restores everything and returns to the interrupted code with sret. stvec ignores the address's low two bits, which hold
 * the mode, so the entry must be 4-byte aligned: with compressed instructions a label can sit on any
 * even address.
 */

#include "Macros.S"

    .equ FRAME_SIZE, 560            /* RiscV64TrapFrame: 70 doublewords, keeping sp 16-byte aligned */
    .equ FRAME_SEPC, 256
    .equ FRAME_SSTATUS, 264
    .equ FRAME_SCAUSE, 272
    .equ FRAME_STVAL, 280
    .equ FRAME_F, 288
    .equ FRAME_FCSR, 544

    /* Every kernel stack lies where address bit 14 is 1, above a 16 KiB guard where it is 0
       (Core/Mm/KernelStackLayout.cs, Hal/Common/BootStack.S). */
    .equ STACK_SHIFT, 14

    .equ LOCAL_KERNEL_STACK_TOP, 24 /* CpuLocal.KernelStackTop */
    .equ LOCAL_USER_STACK, 32       /* CpuLocal.UserStackScratch */
    .equ SSTATUS_SPP, (1 << 8)
    .equ SSTATUS_SUM, (1 << 18)

    .text
    .balign 4
    .global dk_riscv64_trap_entry
    .type dk_riscv64_trap_entry, @function
dk_riscv64_trap_entry:
    /* sscratch is 0 while the hart runs the kernel and its CpuLocal while it runs user code (#29), so the swap
       leaves tp non-zero exactly when the trap came from user mode, with the user's tp in sscratch. */
    csrrw tp, sscratch, tp
    bnez tp, .Lfrom_user

    /* From the kernel: tp back from sscratch, t0 parked there instead. Before storing anything, check that the
       frame lands inside a kernel stack, where address bit STACK_SHIFT is 1, and not in the guard below one: an
       overflowing thread's next store would fault there, and each fault would push another frame lower. Before
       per-CPU data exists tp and sscratch are both 0, and this still holds. */
    csrrw tp, sscratch, t0
    addi t0, sp, -FRAME_SIZE
    slli t0, t0, 63 - STACK_SHIFT
    bgez t0, dk_riscv64_stack_overflow
    csrrw t0, sscratch, zero        /* t0 back; sscratch 0: in the kernel */
    addi sp, sp, -FRAME_SIZE
    sd x4, 32(sp)
    sd x5, 40(sp)
    addi t0, sp, FRAME_SIZE         /* sp when the trap was taken */
    sd t0, 16(sp)
    j .Lsave_rest

    /* From user mode: tp is this hart's CpuLocal, sscratch the user's tp. The frame goes at the top of the
       thread's kernel stack. */
.Lfrom_user:
    sd sp, LOCAL_USER_STACK(tp)
    ld sp, LOCAL_KERNEL_STACK_TOP(tp)
    addi sp, sp, -FRAME_SIZE
    sd x5, 40(sp)
    csrrw t0, sscratch, zero        /* the user's tp; sscratch 0: in the kernel */
    sd t0, 32(sp)
    ld t0, LOCAL_USER_STACK(tp)
    sd t0, 16(sp)

.Lsave_rest:
    /* X[0] holds x0's slot so that X[n] is register n. x2, x4 and x5 are in place. */
    sd zero, 0(sp)
    sd x1, 8(sp)
    sd x3, 24(sp)
    EACH sd, sp, 48, x6, x7, x8, x9, x10, x11, x12, x13, x14, x15, x16, x17, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29, x30, x31
    csrr t0, sepc
    sd t0, FRAME_SEPC(sp)
    csrr t0, sstatus
    sd t0, FRAME_SSTATUS(sp)
    /* A trap inside a checked copy finds SUM set; the handler must not reach user memory. sret restores it. */
    li t1, SSTATUS_SUM
    csrc sstatus, t1
    csrr t0, scause
    sd t0, FRAME_SCAUSE(sp)
    csrr t0, stval
    sd t0, FRAME_STVAL(sp)
    /* C# code uses the F and D registers anywhere, so the trap's own C# must not lose them. The entry
       stub turned sstatus.FS on before any trap could happen. */
    EACH fsd, sp, FRAME_F, f0, f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f12, f13, f14, f15, f16, f17, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27, f28, f29, f30, f31
    frcsr t0
    sd t0, FRAME_FCSR(sp)
    mv a0, sp                       /* RiscV64TrapFrame* */
    call dk_trap_dispatch

    /* sp: the frame. */
dk_riscv64_trap_exit:

    EACH fld, sp, FRAME_F, f0, f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f12, f13, f14, f15, f16, f17, f18, f19, f20, f21, f22, f23, f24, f25, f26, f27, f28, f29, f30, f31
    ld t0, FRAME_FCSR(sp)
    fscsr t0
    /* A trap taken while handling this one overwrote sepc and sstatus; the frame holds this trap's. */
    ld t0, FRAME_SEPC(sp)
    csrw sepc, t0
    ld t0, FRAME_SSTATUS(sp)
    csrw sstatus, t0
    /* Back to user mode (SPP clear): sscratch holds this hart's CpuLocal again, and tp is the user's. Back to
       the kernel, tp is not restored: it is the per-CPU pointer, and a thread preempted on one hart may resume
       on another (#24). Kernel code never changes it. */
    andi t0, t0, SSTATUS_SPP
    bnez t0, 1f
    csrw sscratch, tp
    ld x4, 32(sp)
1:  ld x1, 8(sp)
    ld x3, 24(sp)
    EACH ld, sp, 40, x5, x6, x7, x8, x9, x10, x11, x12, x13, x14, x15, x16, x17, x18, x19, x20, x21, x22, x23, x24, x25, x26, x27, x28, x29, x30, x31
    ld x2, 16(sp)                   /* the interrupted sp: frame + FRAME_SIZE in the kernel, the user's otherwise */
    sret
    .size dk_riscv64_trap_entry, . - dk_riscv64_trap_entry

/* The frame would have landed in a guard. Nothing was saved (t0 is in sscratch), so the report runs on this
   hart's emergency stack and never returns. */
    .type dk_riscv64_stack_overflow, @function
dk_riscv64_stack_overflow:
    addi t0, sp, -FRAME_SIZE
    beqz tp, 1f                     /* tp: this hart's CpuLocal, its emergency stack at offset 16 */
    ld t1, 16(tp)
    bnez t1, 2f
1:  lla t1, dk_emergency_stack_top  /* before per-CPU data exists: the boot hart's, in .bss */
2:  mv sp, t1
    mv a0, t0
    csrr a1, sepc
    csrr a2, stval
    li s0, 0
    call dk_kernel_stack_overflow
    unimp
    .size dk_riscv64_stack_overflow, . - dk_riscv64_stack_overflow

/* int dk_kernel_stack_shift(void): the bit the entry tests, for the kernel's check that its stacks agree. */
    .global dk_kernel_stack_shift
    .type dk_kernel_stack_shift, @function
dk_kernel_stack_shift:
    li a0, STACK_SHIFT
    ret
    .size dk_kernel_stack_shift, . - dk_kernel_stack_shift

/* void dk_riscv64_enter_user(RiscV64TrapFrame* frame, ulong destination): enters user mode for the first time
   (#29) through the trap exit. The frame, built by the caller in its own stack frame, is copied to `destination`,
   at the top of the thread's kernel stack, from the highest word down (memmove's order for a destination above the
   source, since the caller's frames may lie there), with no stack in use until it is done. Its sstatus has SPP
   clear. Interrupts masked. */
    .global dk_riscv64_enter_user
    .type dk_riscv64_enter_user, @function
dk_riscv64_enter_user:
    li t0, FRAME_SIZE
1:  addi t0, t0, -8
    add t1, a0, t0
    ld t2, 0(t1)
    add t1, a1, t0
    sd t2, 0(t1)
    bnez t0, 1b
    mv sp, a1
    j dk_riscv64_trap_exit
    .size dk_riscv64_enter_user, . - dk_riscv64_enter_user
