/*
 * riscv64 kernel entry. Limine (base revision 6) jumps here in S-mode with paging on (Sv48 by
 * default), sstatus = 0x200000000 (FS off: any floating-point instruction traps), stvec = 0, gp = 0,
 * and a stack in bootloader-reclaimable memory. Before any C# runs, this stub:
 *   1. sets sstatus.FS to Initial, because .NET code uses the F and D registers;
 *   2. moves onto the kernel's own stack and calls kmain(requests, image layout).
 * No MMIO is mapped here: the console and the emulator exit go through SBI and semihosting.
 */

    .equ SSTATUS_FS_INITIAL, (1 << 13)

    .text
    .global _start
    .type _start, @function
_start:
    /* 1. Floating point on; tp, the per-CPU pointer (#24), 0 until the kernel sets it. */
    li t0, SSTATUS_FS_INITIAL
    csrs sstatus, t0
    li tp, 0
    csrw sscratch, zero             /* in the kernel (#29): see TrapEntry.S */

    /* 2. Move onto the kernel's own stack (Hal/Common/BootStack.S): Limine's is reclaimable memory.
       LP64D: a0 = the requests block, a1 = the image layout. s0 = ra = 0 ends every backtrace. */
    lla sp, dk_boot_stack_top
    lla a0, dk_limine_requests
    lla a1, dk_image_layout
    li s0, 0
    li ra, 0
    call kmain

1:  wfi
    j 1b
    .size _start, . - _start

/*
 * Where Limine sends each other hart once the kernel writes its goto_address (#24): a0 = its
 * limine_mp_info, on a Limine stack with Limine's tables and FP off, as _start began. FP goes on, then
 * dk_ap_main(CpuLocal*) runs, which moves onto the kernel's tables and a stack of its own and never
 * returns. extra_argument is at offset 32.
 */
    .global dk_ap_entry
    .type dk_ap_entry, @function
dk_ap_entry:
    li t0, SSTATUS_FS_INITIAL
    csrs sstatus, t0
    li tp, 0
    csrw sscratch, zero             /* in the kernel (#29): see TrapEntry.S */
    ld a0, 32(a0)
    li s0, 0
    li ra, 0
    call dk_ap_main
1:  wfi
    j 1b
    .size dk_ap_entry, . - dk_ap_entry
