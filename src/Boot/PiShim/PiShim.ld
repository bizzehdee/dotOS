/* kernel8.img for the Raspberry Pi (#128). Everything is in the file, .bss too, since the firmware may put the initrd right behind it. */
OUTPUT_FORMAT("elf64-littleaarch64")
ENTRY(_start)

SECTIONS
{
    . = 0;
    .head : { KEEP(*(.head)) }
    .text : { *(.text .text.*) *(__managedcode) }
    . = ALIGN(4096);
    .rodata : { *(.rodata .rodata.*) *(.dotnet_eh_table) }
    .rela.dyn : {
        pi_relocations = .;
        *(.rela.dyn)
        pi_relocations_end = .;
    }
    .dynsym : { *(.dynsym) }
    .gnu.hash : { *(.gnu.hash) }
    .hash : { *(.hash) }
    .dynstr : { *(.dynstr) }
    .dynamic : { *(.dynamic) }
    . = ALIGN(4096);
    .data : {
        *(.data .data.*)
        KEEP(*(__modules))
        *(.dk_read_only_after_boot)
        *(.bss .bss.*)
        *(COMMON)
        . = ALIGN(4096);
        /* Something in the last page, so that it is written out. */
        BYTE(0)
        . = ALIGN(4096);
    }
    pi_image_end = .;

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
    .symtab 0 : { *(.symtab) }
    .strtab 0 : { *(.strtab) }
    .shstrtab 0 : { *(.shstrtab) }

    /DISCARD/ : { *(.note.GNU-stack) *(.eh_frame) *(.tdata .tdata.* .tbss .tbss.*) }
}
