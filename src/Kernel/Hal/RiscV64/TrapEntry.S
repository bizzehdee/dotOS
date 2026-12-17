/*
 * riscv64 trap entry (stvec, direct mode). Every exception and interrupt taken to S-mode lands here.
 * It reserves a RiscV64TrapFrame on the current stack, saves x1-x31 (x2 as the stack pointer before the
 * trap), sepc, sstatus, scause, stval, f0-f31 and fcsr, and calls dk_trap_dispatch(frame). If that
 * returns, it restores everything and returns to the interrupted code with sret. stvec ignores the address's low two bits, which hold
 * the mode, so the entry must be 4-byte aligned: with compressed instructions a label can sit on any
 * even address.
 */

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
    fsd f0, FRAME_F + 0(sp)
    fsd f1, FRAME_F + 8(sp)
    fsd f2, FRAME_F + 16(sp)
    fsd f3, FRAME_F + 24(sp)
    fsd f4, FRAME_F + 32(sp)
    fsd f5, FRAME_F + 40(sp)
    fsd f6, FRAME_F + 48(sp)
    fsd f7, FRAME_F + 56(sp)
    fsd f8, FRAME_F + 64(sp)
    fsd f9, FRAME_F + 72(sp)
    fsd f10, FRAME_F + 80(sp)
    fsd f11, FRAME_F + 88(sp)
    fsd f12, FRAME_F + 96(sp)
    fsd f13, FRAME_F + 104(sp)
    fsd f14, FRAME_F + 112(sp)
    fsd f15, FRAME_F + 120(sp)
    fsd f16, FRAME_F + 128(sp)
    fsd f17, FRAME_F + 136(sp)
    fsd f18, FRAME_F + 144(sp)
    fsd f19, FRAME_F + 152(sp)
    fsd f20, FRAME_F + 160(sp)
    fsd f21, FRAME_F + 168(sp)
    fsd f22, FRAME_F + 176(sp)
    fsd f23, FRAME_F + 184(sp)
    fsd f24, FRAME_F + 192(sp)
    fsd f25, FRAME_F + 200(sp)
    fsd f26, FRAME_F + 208(sp)
    fsd f27, FRAME_F + 216(sp)
    fsd f28, FRAME_F + 224(sp)
    fsd f29, FRAME_F + 232(sp)
    fsd f30, FRAME_F + 240(sp)
    fsd f31, FRAME_F + 248(sp)
    frcsr t0
    sd t0, FRAME_FCSR(sp)
    mv a0, sp                       /* RiscV64TrapFrame* */
    call dk_trap_dispatch

    /* sp: the frame. */
dk_riscv64_trap_exit:

    fld f0, FRAME_F + 0(sp)
    fld f1, FRAME_F + 8(sp)
    fld f2, FRAME_F + 16(sp)
    fld f3, FRAME_F + 24(sp)
    fld f4, FRAME_F + 32(sp)
    fld f5, FRAME_F + 40(sp)
    fld f6, FRAME_F + 48(sp)
    fld f7, FRAME_F + 56(sp)
    fld f8, FRAME_F + 64(sp)
    fld f9, FRAME_F + 72(sp)
    fld f10, FRAME_F + 80(sp)
    fld f11, FRAME_F + 88(sp)
    fld f12, FRAME_F + 96(sp)
    fld f13, FRAME_F + 104(sp)
    fld f14, FRAME_F + 112(sp)
    fld f15, FRAME_F + 120(sp)
    fld f16, FRAME_F + 128(sp)
    fld f17, FRAME_F + 136(sp)
    fld f18, FRAME_F + 144(sp)
    fld f19, FRAME_F + 152(sp)
    fld f20, FRAME_F + 160(sp)
    fld f21, FRAME_F + 168(sp)
    fld f22, FRAME_F + 176(sp)
    fld f23, FRAME_F + 184(sp)
    fld f24, FRAME_F + 192(sp)
    fld f25, FRAME_F + 200(sp)
    fld f26, FRAME_F + 208(sp)
    fld f27, FRAME_F + 216(sp)
    fld f28, FRAME_F + 224(sp)
    fld f29, FRAME_F + 232(sp)
    fld f30, FRAME_F + 240(sp)
    fld f31, FRAME_F + 248(sp)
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
    ld x5, 40(sp)
    ld x6, 48(sp)
    ld x7, 56(sp)
    ld x8, 64(sp)
    ld x9, 72(sp)
    ld x10, 80(sp)
    ld x11, 88(sp)
    ld x12, 96(sp)
    ld x13, 104(sp)
    ld x14, 112(sp)
    ld x15, 120(sp)
    ld x16, 128(sp)
    ld x17, 136(sp)
    ld x18, 144(sp)
    ld x19, 152(sp)
    ld x20, 160(sp)
    ld x21, 168(sp)
    ld x22, 176(sp)
    ld x23, 184(sp)
    ld x24, 192(sp)
    ld x25, 200(sp)
    ld x26, 208(sp)
    ld x27, 216(sp)
    ld x28, 224(sp)
    ld x29, 232(sp)
    ld x30, 240(sp)
    ld x31, 248(sp)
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
