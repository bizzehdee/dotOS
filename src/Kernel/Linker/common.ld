/*
 * Kernel image layout shared by every architecture, included by <arch>.ld. The image is position
 * independent: Limine moves it to a random place in the top 2 GiB (plan D10, #105). Text, read-only data and writable data each get
 * their own PT_LOAD segment starting on a fresh page, so no page is both writable and executable
 * (W^X, plan P1). The link uses --orphan-handling=error, so every input section must be placed here.
 */

PHDRS
{
    text   PT_LOAD FLAGS(5);    /* R X */
    rodata PT_LOAD FLAGS(4);    /* R   */
    data   PT_LOAD FLAGS(6);    /* R W */
    dynamic PT_DYNAMIC FLAGS(4);
}

/* Absolute, so it stays as it is when the image moves. */
dk_linked_text_start = 0xffffffff80000000;

SECTIONS
{
    . = 0xffffffff80000000;

    .text : {
        dk_text_start = .;
        /* In pages of its own: all that a program's page tables have of the code on some x64 CPUs (#113). Empty elsewhere. */
        dk_entry_text_start = .;
        *(.entry.text)
        . = ALIGN(4096);
        dk_entry_text_end = .;
        *(.text .text.*)
        *(__managedcode)
        dk_text_end = .;
    } :text

    . = ALIGN(4096);
    dk_rodata_start = .;
    .rodata : {
        *(.rodata .rodata.*)
        *(.dotnet_eh_table)
    } :rodata
    /* Loaded: the x64 panic unwinds with it (wiki page Traps-and-panics). */
    .eh_frame : {
        dk_eh_frame_start = .;
        KEEP(*(.eh_frame))
        dk_eh_frame_end = .;
    } :rodata
    /* For Limine, which applies the relocations. ld.lld makes the symbol and hash tables for every
       position-independent image, with nothing in them. */
    .rela.dyn : { *(.rela.dyn) } :rodata
    .dynsym : { *(.dynsym) } :rodata
    .gnu.hash : { *(.gnu.hash) } :rodata
    .hash : { *(.hash) } :rodata
    .dynstr : { *(.dynstr) } :rodata
    .dynamic : { *(.dynamic) } :rodata :dynamic
    dk_rodata_end = .;

    . = ALIGN(4096);
    dk_data_start = .;
    /* Written once early in boot, before the switch to the kernel's own page tables, which map this
       page read-only: the stack cookie (wiki page Runtime-helpers). */
    .dk_read_only_after_boot : {
        dk_read_only_after_boot_start = .;
        KEEP(*(.dk_read_only_after_boot))
        . = ALIGN(4096);
        dk_read_only_after_boot_end = .;
    } :data
    .data : {
        /* Limine's request delimiters must enclose the requests, in this order. */
        KEEP(*(.limine_requests_start))
        KEEP(*(.limine_requests))
        KEEP(*(.limine_requests_end))
        *(.data .data.*)
        KEEP(*(__modules))
    } :data
    .bss : {
        *(.bss .bss.*)
        *(COMMON)
    } :data
    dk_data_end = .;

    /* DWARF, kept for source-level debugging (plan section 16); not loaded. */
    .debug_info 0 : { *(.debug_info) }
    .debug_abbrev 0 : { *(.debug_abbrev) }
    .debug_line 0 : { *(.debug_line) }
    .debug_line_str 0 : { *(.debug_line_str) }
    .debug_str 0 : { *(.debug_str) }
    .debug_str_offsets 0 : { *(.debug_str_offsets) }
    .debug_addr 0 : { *(.debug_addr) }
    .debug_aranges 0 : { *(.debug_aranges) }
    .debug_ranges 0 : { *(.debug_ranges) }
    .debug_rnglists 0 : { *(.debug_rnglists) }
    .debug_loc 0 : { *(.debug_loc) }
    .debug_loclists 0 : { *(.debug_loclists) }
    .debug_frame 0 : { *(.debug_frame) }
    .comment 0 : { *(.comment) }

    /* Linker-generated tables; named so --orphan-handling=error accepts them. */
    .symtab 0 : { *(.symtab) }
    .strtab 0 : { *(.strtab) }
    .shstrtab 0 : { *(.shstrtab) }

    /DISCARD/ : {
        *(.note.GNU-stack)
        /* Thread-local storage: ILC always emits a small .tdata. The kernel bans [ThreadStatic]
           (plan M3), so anything that refers to it fails the link here instead of producing a TLS
           segment the kernel never sets up. */
        *(.tdata .tdata.* .tbss .tbss.*)
    }
}
