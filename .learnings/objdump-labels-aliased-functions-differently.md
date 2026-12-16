# llvm-objdump and GNU objdump label an aliased function differently

Established: 2026-12-16

An `[UnmanagedCallersOnly(EntryPoint = "…")]` or `[RuntimeExport]` method has two symbols at one
address: ILC's mangled name and the export name. llvm-objdump 21 labels the function with the
export name (`<kmain>:`, `<probe_stackalloc>:`); GNU objdump 2.46 used the mangled name
(`…KernelMain__Run`, `…Features__StackAlloc`). GNU objdump also writes alternative encodings with
a `.s` suffix (`movq.s %rdi,%rsp`), which llvm-objdump does not.

**Evidence:** `RedZoneTests` looked for the mangled names it had been written against with GNU
objdump, and failed under llvm-objdump with "Filter not matched" (2026-12-16).

**Apply:** a test that parses disassembly names the disassembler it runs (`RedZoneTests` uses
llvm-objdump) and expects that disassembler's labels; prefer the export name for exported functions.
