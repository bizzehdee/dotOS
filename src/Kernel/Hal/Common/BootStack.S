/*
 * The boot CPU's kernel stack. Limine's own stack is bootloader-reclaimable memory, which the frame
 * allocator will hand out (M2), so each entry stub moves onto this one before any C# runs. Page
 * aligned so that a guard page can sit below it once the kernel owns its page tables.
 */

    .equ BOOT_STACK_SIZE, 64 * 1024

    .bss
    .balign 4096
    .global dk_boot_stack_base
dk_boot_stack_base:
    .skip BOOT_STACK_SIZE
    .global dk_boot_stack_top
dk_boot_stack_top:
