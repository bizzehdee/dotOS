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

/*
 * Where the SBI starts a hart that was stopped (#101): at this code's physical address, with paging and interrupts off, a0 = its hart ID and a1 = the
 * physical address of { satp, stack top, dk_hart_restarted, CpuLocal } (RiscV64Smp). Paging goes on with the write of satp. The kernel's tables do not map
 * this address, so the next fetch faults, and stvec sends the hart on at the address the kernel is linked at.
 */
    .balign 4
    .global dk_hart_restart
    .type dk_hart_restart, @function
dk_hart_restart:
    ld t0, 0(a1)
    ld sp, 8(a1)
    ld t1, 16(a1)
    ld a0, 24(a1)
    csrw stvec, t1
    sfence.vma
    csrw satp, t0
1:  wfi
    j 1b
    .size dk_hart_restart, . - dk_hart_restart

/* stvec holds only addresses that are a multiple of 4. */
    .balign 4
    .type dk_hart_restarted, @function
dk_hart_restarted:
    sfence.vma
    li t0, SSTATUS_FS_INITIAL
    csrs sstatus, t0
    li tp, 0
    csrw sscratch, zero             /* in the kernel (#29): see TrapEntry.S */
    li s0, 0
    li ra, 0
    call dk_ap_main
1:  wfi
    j 1b
    .size dk_hart_restarted, . - dk_hart_restarted

/* ulong dk_hart_restart_address(void), ulong dk_hart_restarted_address(void): where the two above are linked. */
#include "Macros.S"
    LEAF dk_hart_restart_address, "lla a0, dk_hart_restart"

    LEAF dk_hart_restarted_address, "lla a0, dk_hart_restarted"
