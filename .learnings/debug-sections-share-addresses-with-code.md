# Symbols of debug sections have addresses that look like code

Established: 2027-01-01 (#246)

Sections with debugging information are not loaded and begin at address 0. Clang puts mapping symbols (`$d`) into them on arm64, and the linker keeps them. In a position-independent
image, which begins near 0 too, such a symbol can have the address of any code. The Cortex-A53 workaround took one for "data begins here" and skipped the rest of a function, in
`device` and `package`; the test for it used the same reader and saw nothing.

**Evidence:** `llvm-readelf -sW` of `package`: `$d` at 0x1510f in section 22 (`.debug_info`), inside `MontgomeryField.Multiply` at 0x150c0.

**Apply:** when reading an ELF file's symbols by address, look at the section first (`st_shndx`, and there `SHF_ALLOC`). A check that shares its reader with what it checks cannot find
the reader's mistakes.
