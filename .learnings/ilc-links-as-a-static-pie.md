# ILC's output links as a static PIE with only RELATIVE relocations

Established: 2026-12-17

An ILC object compiled with the kernel's flags (`--targetos:linux --nativelib`) links with
`ld.lld -pie --no-dynamic-linker -z text -z relro -z now` into an `ET_DYN` image whose only dynamic relocations
are `R_X86_64_RELATIVE`, `R_AARCH64_RELATIVE` or `R_RISCV_RELATIVE`: no symbols to resolve, no PLT, no text
relocations. That is what lets the kernel's loader for Init be a few hundred lines that add the load base to
each relocated word. x64 and arm64 images carry a `PT_TLS` template (24 bytes in the first probe: the corlib's
inlined thread statics); riscv64 carries none, since its ILC uses no ELF TLS. riscv64 images also carry a
`PT_RISCV_ATTRIBUTES` header (0x70000003), never loaded, which a strict loader must accept for RISC-V.

**Evidence:** a probe and then Init, linked on 2026-12-17 and read with `llvm-readelf -h -l -r -d`: 51, then
66 RELATIVE relocations on x64, and only `DT_RELA*`, `DT_FLAGS(_1)`, `DT_DEBUG`, symbol and hash tags in the
dynamic section; the riscv64 Init was first refused for its attributes header.

**Apply:** keep the user link flags in `dk_link_user`; if an ILC update or a new language feature brings
another relocation type or dynamic tag, the loader refuses the image and names the rule
(`ElfLoader.Describe`), and the parser's allow-lists are the place to extend.
