/*
 * Storage for the x64 trap tables, filled in by X64Trap.Initialise. Limine's GDT is in
 * bootloader-reclaimable memory and its IDT is undefined, so the kernel brings its own.
 */

    .equ IST_STACK_SIZE, 16384

    .bss

    .balign 16
    .global dk_x64_gdt
dk_x64_gdt:
    .zero 5 * 8                     /* null, kernel code, kernel data, TSS (two slots) */
    .size dk_x64_gdt, . - dk_x64_gdt

    .balign 16
    .global dk_x64_tss
dk_x64_tss:
    .zero 104
    .size dk_x64_tss, . - dk_x64_tss

    .balign 4096
    .global dk_x64_idt
dk_x64_idt:
    .zero 256 * 16
    .size dk_x64_idt, . - dk_x64_idt

    /* IST1 for #DF, IST2 for NMI, IST3 for #MC: each runs on a known-good stack. */
    .balign 4096
dk_x64_ist_stacks:
    .zero 3 * IST_STACK_SIZE

    .section .rodata
    .balign 8
    /* Read by X64Trap through dk_x64_trap_tables(); matches X64TrapTables. */
dk_x64_trap_table_addresses:
    .quad dk_x64_gdt
    .quad dk_x64_tss
    .quad dk_x64_idt
    .quad dk_x64_ist_stacks + 1 * IST_STACK_SIZE
    .quad dk_x64_ist_stacks + 2 * IST_STACK_SIZE
    .quad dk_x64_ist_stacks + 3 * IST_STACK_SIZE
    .quad dk_x64_trap_stubs

    .text
/* X64TrapTables* dk_x64_trap_tables(void) */
    .global dk_x64_trap_tables
    .type dk_x64_trap_tables, @function
dk_x64_trap_tables:
    lea dk_x64_trap_table_addresses(%rip), %rax
    ret
    .size dk_x64_trap_tables, . - dk_x64_trap_tables
