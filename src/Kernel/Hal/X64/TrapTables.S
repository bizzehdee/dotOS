/*
 * Storage for the x64 trap tables, filled in by X64Trap.Initialise. Limine's GDT is in
 * bootloader-reclaimable memory and its IDT is undefined, so the kernel brings its own.
 *
 * What the CPU touches on its way in and out of user mode is in whole pages of its own, since those are all that a program's page
 * tables have of the kernel on a CPU that Meltdown affects (#113, X64Mmu).
 */

    .equ IST_STACK_SIZE, 16384
    .equ CPU_BLOCK_SIZE, 12288      /* X64Trap.BlockBytes */
    .equ MAX_CPUS, 64               /* IHalSmp.MaxCpus */

    .bss

    /* A block for each CPU: its TSS with the I/O permission bitmap, its GDT, and up to the end the stack that a trap from user mode
       begins on while the program's page tables are in use. */
    .balign 4096
dk_x64_cpu_blocks:
    .zero MAX_CPUS * CPU_BLOCK_SIZE

    .balign 4096
    .global dk_x64_idt
dk_x64_idt:
    .zero 256 * 16
    .size dk_x64_idt, . - dk_x64_idt

    /* IST1 for #DF, IST2 for NMI, IST3 for #MC: each runs on a known-good stack. */
    .balign 4096
dk_x64_ist_stacks:
    .zero 3 * IST_STACK_SIZE
dk_x64_ist_stacks_end:

    .section .rodata
    .balign 8
    /* Read by X64Trap through dk_x64_trap_tables(); matches X64TrapTables. */
dk_x64_trap_table_addresses:
    .quad dk_x64_cpu_blocks
    .quad dk_x64_idt
    .quad dk_x64_ist_stacks + 1 * IST_STACK_SIZE
    .quad dk_x64_ist_stacks + 2 * IST_STACK_SIZE
    .quad dk_x64_ist_stacks_end
    .quad dk_x64_trap_stubs
    .quad dk_entry_text_start
    .quad dk_entry_text_end

    .text
/* X64TrapTables* dk_x64_trap_tables(void) */
    .global dk_x64_trap_tables
    .type dk_x64_trap_tables, @function
dk_x64_trap_tables:
    lea dk_x64_trap_table_addresses(%rip), %rax
    ret
    .size dk_x64_trap_tables, . - dk_x64_trap_tables
