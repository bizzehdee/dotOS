/* arm64 kernel image: kernel.elf for Limine. The layout is in common.ld. */
OUTPUT_FORMAT("elf64-littleaarch64")
ENTRY(_start)
INCLUDE common.ld
