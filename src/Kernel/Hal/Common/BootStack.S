/*
 * The boot CPU's kernel stack. Limine's own stack is bootloader-reclaimable memory, which the frame
 * allocator will hand out (M2), so each entry stub moves onto this one before any C# runs.
 *
 * Every kernel stack has the same shape (docs/toolchain.md, "Threads and context switch"): 16 KiB in the
 * upper half of a 32 KiB-aligned slot whose lower half is an unmapped guard, so inside a stack address
 * bit 14 is 1 and in its guard it is 0. The arm64 and riscv64 trap entries test that bit before saving
 * anything, and the kernel's page tables leave this stack's guard unmapped (KernelAddressSpace).
 */

    .equ KERNEL_STACK_SIZE, 16 * 1024

    .bss
    .balign 2 * KERNEL_STACK_SIZE
    .global dk_boot_stack_guard
dk_boot_stack_guard:
    .skip KERNEL_STACK_SIZE
    .global dk_boot_stack_base
dk_boot_stack_base:
    .skip KERNEL_STACK_SIZE
    .global dk_boot_stack_top
dk_boot_stack_top:

    /* Where a CPU goes when its stack overflowed: the same shape, so a trap taken while reporting the
       overflow passes the entry check. One for now; one per CPU arrives with SMP (#24). */
    .balign 2 * KERNEL_STACK_SIZE
    .skip KERNEL_STACK_SIZE
    .global dk_emergency_stack_base
dk_emergency_stack_base:
    .skip KERNEL_STACK_SIZE
    .global dk_emergency_stack_top
dk_emergency_stack_top:
