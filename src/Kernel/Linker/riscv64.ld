/* riscv64 kernel image: kernel.elf for Limine. The layout is in common.ld. */
OUTPUT_FORMAT("elf64-littleriscv")
ENTRY(_start)
INCLUDE common.ld

/* ld.lld writes the RISC-V attributes section (the ISA string the objects were built for). It is not
   loaded; named here so --orphan-handling=error accepts it. */
SECTIONS
{
    .riscv.attributes 0 : { *(.riscv.attributes) }
}
