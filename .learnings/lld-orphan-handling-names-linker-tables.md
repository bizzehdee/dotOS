# `--orphan-handling=error` also rejects lld's own tables

Established: 2026-12-16

`ld.lld --orphan-handling=error` treats the sections the linker generates, `.symtab`, `.strtab`
and `.shstrtab`, as orphans unless the linker script names them, and fails with
`<internal>:(.symtab) is being placed in '.symtab'`. `src/Kernel/Linker/common.ld` places them at
address 0 next to the debug sections.

**Evidence:** the first link of `out/x64/kernel.elf` with lld 21.1.8 on 2026-12-16.

**Apply:** keep those three entries when editing the linker scripts. Any new input section (for
example one a newer ILC emits) must be placed or discarded explicitly; the error is the point.
