# Learnings

- [repository-uses-sha256-objects.md](repository-uses-sha256-objects.md): the GitHub repository uses SHA-256 object IDs; read before initialising, cloning, or fixing a failed fetch.
- [agent-framework-local-modifications.md](agent-framework-local-modifications.md): which generated agent-framework files were changed for GitHub-issue task tracking; read before regenerating or updating the framework.
- [ilc-scanner-roots-managed-helpers.md](ilc-scanner-roots-managed-helpers.md): the twelve managed helpers every DotKernel system module must define for ILC; read before changing `DotKernel.Corlib` or upgrading ILCompiler.
- [updated-memory-safety-rules-not-enforced.md](updated-memory-safety-rules-not-enforced.md): the C# 15 `updated-memory-safety-rules` flag is silently ignored by SDK 11.0.100; read before relying on it or upgrading the SDK.
- [publishaot-cannot-use-custom-corlib.md](publishaot-cannot-use-custom-corlib.md): why the build calls ilc directly instead of using PublishAot; read before changing how ILC is invoked.
- [ilc-throw-helpers-name-load-failures.md](ilc-throw-helpers-name-load-failures.md): why `DotKernel.Corlib` keeps `ThrowTypeLoadException` and its siblings; read before removing a throw helper or changing ILC warning options.
- [ilc-devirtualises-probe-calls.md](ilc-devirtualises-probe-calls.md): ILC turns small interface and virtual call sets into type tests; read before writing code meant to exercise a dispatch helper.
- [limine-arm64-entry-state.md](limine-arm64-entry-state.md): what Limine base revision 6 leaves the arm64 entry stub to do (FP/SIMD, mapping the UART, selecting SP_EL1); read before changing `Hal/Arm64/Entry.S` or the Limine requests.
- [aavmf-faults-under-cpu-max.md](aavmf-faults-under-cpu-max.md): why arm64 QEMU runs use `-cpu cortex-a72`; read before changing the arm64 CPU model or when arm64 hangs after the firmware banner.
- [lld-orphan-handling-names-linker-tables.md](lld-orphan-handling-names-linker-tables.md): the linker script must name `.symtab`, `.strtab` and `.shstrtab`; read before editing `src/Kernel/Linker/`.
- [file-based-app-concurrent-first-build.md](file-based-app-concurrent-first-build.md): concurrent first runs of `dotnet run --file` collide; read before adding a file-based tool that scripts or tests may run in parallel.
- [objdump-labels-aliased-functions-differently.md](objdump-labels-aliased-functions-differently.md): the two disassemblers label exported functions differently; read before writing a test that parses disassembly.
- [static-abstract-needs-runtime-feature.md](static-abstract-needs-runtime-feature.md): the corlib must declare `RuntimeFeature.VirtualStaticsInInterfaces` for the HAL contracts to compile; read before removing corlib constants or adding a C# feature that needs runtime support.
- [ilc-preinitialises-literal-reference-statics.md](ilc-preinitialises-literal-reference-statics.md): reference statics holding string literals work without a runtime or write barrier; read before deciding what kernel state may hold references.
- [arm64-pan-needs-armv8-1-assembly.md](arm64-pan-needs-armv8-1-assembly.md): `msr pan` needs `.arch armv8.1-a`; read before adding an instruction above ARMv8.0 to the arm64 HAL.
- [qemu-last-cpu-option-wins.md](qemu-last-cpu-option-wins.md): a later `-cpu` replaces `run.sh`'s, and qemu64 still boots; read before testing on other CPU models.
- [limine-x64-entry-state.md](limine-x64-entry-state.md): which CR0/CR4/EFER bits Limine sets on x64 and what the kernel must turn on itself; read before changing `Hal/X64/Entry.S` or `X64Cpu`.
- [ilc-function-pointer-calls-need-helpers.md](ilc-function-pointer-calls-need-helpers.md): which C# function pointer calls make ILC demand GC-transition or GC-poll helpers; read before calling through a code address in the kernel.
