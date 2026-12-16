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
    /* 1. Floating point on. */
    li t0, SSTATUS_FS_INITIAL
    csrs sstatus, t0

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
