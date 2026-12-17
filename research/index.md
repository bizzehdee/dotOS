# Research index

Archived external sources the project relies on. Each entry says what the source is, which version, where the copy lives, where it came from, and what was taken from it.

## ILCompiler (NativeAOT) 11.0.0 source

- **What:** ILCompiler source files from `dotnet/runtime`, MIT licence (the notice is kept in each file).
- **Version:** tag `v11.0.0`, which matches the pinned ILCompiler package 11.0.0. Retrieved 2026-12-16.
- **Archived:** `research/sources/dotnet-runtime-v11.0.0/`
- **Origin:** `https://github.com/dotnet/runtime/tree/v11.0.0/src/coreclr/tools`. Files: `aot/ILCompiler.Compiler/Compiler/JitHelper.cs`, `aot/ILCompiler.Compiler/Compiler/ILScanner.cs`, `Common/TypeSystem/IL/Stubs/UnsafeIntrinsics.cs`, `Common/TypeSystem/IL/NativeAotILProvider.cs`, `Common/Compiler/MethodExtensions.cs`, `aot/ILCompiler.RyuJit/JitInterface/CorInfoImpl.RyuJit.cs`, `aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/NodeFactory.cs`, `Common/TypeSystem/IL/Stubs/TypeSystemThrowingILEmitter.cs`, `aot/ILCompiler.Compiler/Compiler/DelegateCreationInfo.cs`, `Common/TypeSystem/IL/Stubs/DelegateThunks.cs`, `Common/TypeSystem/IL/Stubs/DelegateMethodILEmitter.cs`; and from the runtime library, `src/coreclr/nativeaot/System.Private.CoreLib/src/System/Delegate.cs` and `src/coreclr/nativeaot/System.Private.CoreLib/src/Internal/Runtime/CompilerHelpers/ThrowHelpers.cs`.

**Extract, for writing `DotKernel.Corlib` and the kernel runtime helpers:**
- `ILScanner.Scan()` roots 12 helpers in every compilation, whether the code uses them or not: `System.Buffer.BulkMoveWithWriteBarrier`; `System.SpanHelpers.Memmove`, `Fill` and `ClearWithoutReferences`; and `System.Runtime.TypeCast` `CheckCastAny`, `CheckCastInterface`, `CheckCastClass`, `CheckCastClassSpecial`, `IsInstanceOfAny`, `IsInstanceOfInterface`, `IsInstanceOfClass` and `IsInstanceOfException`. A custom system module must define them all, or ILC stops with `Expected type '…' not found in module`.
- `JitHelper.GetEntryPoint()` maps each JIT helper either to a **native symbol** that the image must define (for example `RhpThrowEx`, `RhpNewFast`, `RhpAssignRef`, or on arm64 `RhpAssignRefArm64`, `RhpReversePInvoke`, `RhpFallbackFailFast`, `memset`, `fmod`), or to a **managed method** that ILC looks up by namespace, type and name in the system module (`ThrowHelpers.Throw*`, `RuntimeExports.RhBox`, `TypeCast.StelemRef`, `Math.DivInt64`, and others).
- `NativeAotILProvider` replaces the body of any `[Intrinsic]` method on a type named `System.Runtime.CompilerServices.Unsafe` with IL from `UnsafeIntrinsics`. It matches by type and method name, so a custom system module gets the real `Unsafe` code generation. Supported names include `As`, `AsRef`, `AsPointer`, `Add`, `AddByteOffset`, `AreSame`, `IsAddressLessThan`, `NullRef`, `IsNullRef`, `SizeOf`, `Read` and `Write`.
- `MethodExtensions` reads `System.Runtime.RuntimeImportAttribute` (symbol name = the last positional argument) and `System.Runtime.RuntimeExportAttribute` (the first positional argument, or the `EntryPoint` named argument). Both attributes must live in namespace `System.Runtime`.
- `CorInfoImpl.RyuJit.cs` sends every interface call to one native stub: `CORINFO_HELP_INTERFACEDISPATCH_FOR_SLOT` becomes `RhpInterfaceDispatch` (or `RhpInterfaceDispatchGuarded` when Control Flow Guard is on, which DotKernel does not use). `CORINFO_HELP_INTERFACELOOKUP_FOR_SLOT` becomes `RhpResolveInterfaceMethodFast`. The generic virtual method lookup is `RhpDispatchResolve` (in `JitHelper.cs`).
- `NodeFactory.s_helperEntrypointNames` lists five managed helpers found by namespace, type and name: `System.Runtime.CompilerServices.ClassConstructorRunner` `CheckStaticClassConstructionReturnGCStaticBase`, `…NonGCStaticBase` and `…ThreadStaticBase`; and `Internal.Runtime.ThreadStatics` `GetThreadStaticBaseForType` and `GetInlinedThreadStaticBaseSlow`. A feature that needs them (a static constructor ILC cannot run at compile time, or `[ThreadStatic]`) fails to compile without them.
- Delegates: the NativeAOT `System.Delegate` declares `_helperObject`, `_target`, `_methodPtr` and `_extraFunctionPointerOrData`, in that order. ILC reads `_target` and `_methodPtr` by name in `DelegateMethodILEmitter` (the `Invoke` body), and the other two in `DelegateThunks`. `DelegateCreationInfo` names the constructor helpers ILC calls on `System.Delegate`: `InitializeOpenStaticThunk`, `InitializeClosedStaticThunk`, `InitializeClosedInstance`, `InitializeClosedInstanceSlow`, `InitializeClosedInstanceWithGVMResolution` and `InitializeClosedInstanceToInterface`. Their signatures are in `Delegate.cs`.
- `TypeSystemThrowingILEmitter` replaces the body of a method ILC cannot compile with a call to `Internal.Runtime.CompilerHelpers.ThrowHelpers` `ThrowTypeLoadException` (or `ThrowTypeLoadExceptionWithArgument`, `ThrowMissingFieldException`, `ThrowMissingMethodException`, `ThrowFileNotFoundException`, `ThrowInvalidProgramException[WithArgument]`, `ThrowBadImageFormatException`, `ThrowMarshalDirectiveException`). Each takes an `ExceptionStringID` first, then the strings that describe the failure. The runtime's signatures are in `ThrowHelpers.cs`, and ILC checks only the parameter count. With these present, ILC 11 still fails the build with `error IL1005` naming the type that failed to load; without them, the error names only the missing helper.

## dotnet/runtime 11.0.1: the JIT build rules

- **What:** two build files from `dotnet/runtime`, MIT licence (`LICENSE.TXT` from the same tag kept beside them).
- **Version:** tag `v11.0.1`, commit `ee358105ac01d75539f3b08a5afd8230664af4ff`, which matches the pinned ILCompiler 11.0.1. Retrieved 2026-12-16.
- **Archived:** `research/sources/dotnet-runtime-v11.0.1/` (`jit-CMakeLists.txt`, `runtime.proj`, `LICENSE.TXT`, and for the kernel heap `MethodTable.h`, `portable.cpp`, `ObjectLayout.h` from `src/coreclr/nativeaot/Runtime/`)
- **Origin:** `https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/jit/CMakeLists.txt` and `https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/runtime.proj`.

**Extract, for building the riscv64 JIT (`build/lib/clrjit.sh`, `docs/toolchain.md` "riscv64 JIT"):**
- On an x64 or arm64 host, `jit/CMakeLists.txt` builds the cross-JITs `clrjit_universal_arm64_<host>`, `clrjit_unix_x64_<host>`, `clrjit_win_x64_<host>` and others. `clrjit_unix_loongarch64_<host>` and `clrjit_unix_riscv64_<host>` are built only when `CLR_CMAKE_BUILD_COMMUNITY_ALTJITS` is 1. Microsoft's ILCompiler package ships the former set, not the community ones.
- `runtime.proj` maps the `clr.alljitscommunity` subset to `build-runtime.sh -component alljits -cmakeargs "-DCLR_CMAKE_BUILD_COMMUNITY_ALTJITS=1"`.
- Each cross-JIT is installed into the `alljits` component; with `CLR_CROSS_COMPONENTS_BUILD` the host JIT is not copied into `sharedFramework`, which is all that flag changes in the JIT's own build rules.

## RISC-V specifications: SBI, supervisor ISA, semihosting

- **What:** excerpts of three RISC-V International specifications, each with its repository's `LICENSE`:
  - SBI v3.0: `ext-base.adoc`, `ext-debug-console.adoc`, `binary-encoding.adoc`, and for M4 `ext-time.adoc` (CC-BY-4.0);
  - the privileged architecture's supervisor chapter, `supervisor.adoc`, and for M4 `machine.adoc` (the `mstatus`.FS encoding and `menvcfg`.STCE), `sstc.adoc`, `csrs.adoc` (CSR numbers) and the two figures `sipreg-standard.edn` and `siereg-standard.edn` (CC-BY-4.0). The extra files come from the same release's `src/priv/` directory; `modules/priv/pages/` holds only links to them;
  - the semihosting binary interface, `binary-interface.adoc` (CC-BY-SA-4.0).
- **Version:** `riscv-non-isa/riscv-sbi-doc` tag `v3.0` (commit `c33ad9f4`); `riscv/riscv-isa-manual` release `riscv-isa-release-25d24b1-2026-12-15` (commit `25d24b1f`); `riscv-non-isa/riscv-semihosting` tag `1.0` (commit `fea5e3d3`). Retrieved 2026-12-16; the M4 files 2026-12-17.
- **Archived:** `research/sources/riscv-sbi-v3.0/`, `research/sources/riscv-privileged-25d24b1/`, `research/sources/riscv-semihosting-1.0/`
- **Origin:** `https://github.com/riscv-non-isa/riscv-sbi-doc/tree/v3.0/src`, `https://github.com/riscv/riscv-isa-manual/blob/riscv-isa-release-25d24b1-2026-12-15/modules/priv/pages/supervisor.adoc` (and `src/priv/machine.adoc`, `src/priv/sstc.adoc`, `src/priv/csrs.adoc`, `src/priv/images/bytefield/s{i,ie}preg-standard.edn` at the same release), `https://github.com/riscv-non-isa/riscv-semihosting/blob/1.0/src/binary-interface.adoc`.

**Extract, for the riscv64 HAL (`src/Kernel/Hal/RiscV64/`):**
- An SBI call puts the extension ID in `a7`, the function ID in `a6` and arguments in `a0`–`a5`, then `ecall`; it returns `sbiret { error in a0, value in a1 }`, and the callee preserves every other register.
- Base extension, EID `0x10`: FID 3 `sbi_probe_extension(eid)` returns 0 if absent; FIDs 4, 5 and 6 return `mvendorid`, `marchid` and `mimpid`, for which 0 is always legal.
- Debug Console extension, EID `0x4442434E` ("DBCN"): FID 2 `sbi_debug_console_write_byte(byte)` writes one byte, with no address to translate. It replaces the legacy console putchar, EID `0x01`.
- `sstatus` (SXLEN 64): SIE bit 1, SPIE 5, SPP 8, VS bits 9–10, FS bits 13–14, SUM bit 18, MXR bit 19. With SUM = 0, an S-mode access to a page U-mode can access faults.
- `scause`: top bit = interrupt. Exceptions: 0 instruction misaligned, 1 instruction access fault, 2 illegal instruction, 3 breakpoint, 4 load misaligned, 5 load access fault, 6 store/AMO misaligned, 7 store/AMO access fault, 8 and 9 environment call from U- and S-mode, 12 instruction page fault, 13 load page fault, 15 store/AMO page fault, 18 software check, 19 hardware error. Interrupts: 1 supervisor software, 5 supervisor timer, 9 supervisor external, 13 counter overflow.
- `satp`.MODE (bits 63–60): 8 = Sv39, 9 = Sv48, 10 = Sv57; PPN in bits 43–0. A PTE has V, R, W, X, U, G, A, D in bits 0–7 and the PPN from bit 10; R or X set makes a leaf; W without R is reserved; a superpage's PPN must be aligned to its size. The page-fault causes do not say whether the page was missing or the access forbidden.
- Semihosting: `slli x0, x0, 0x1f; ebreak; srai x0, x0, 7`, all 32-bit, with the operation in `a0` and its argument in `a1`; the sequence and its data must be mapped.

**Extract, for M4 interrupts and time on riscv64 (timer, trap stubs):**
- SBI Timer extension, EID `0x54494D45` ("TIME"), FID 0 `sbi_set_timer(uint64 stime_value)`: `stime_value` is an absolute `time` value. Setting a time in the future must clear the pending timer interrupt, whether or not it is masked; to stop timer interrupts, pass `(uint64)-1` or clear `sie`.STIE. It always returns `SBI_SUCCESS`. It replaces the legacy EID `0x00`.
- Sstc: CSR `stimecmp` is `0x14D` (64-bit on RV64; `stimecmph` `0x15D` is RV32 only). `sip`.STIP is pending whenever `time` ≥ `stimecmp` (unsigned), and stays pending until `stimecmp` is written with a value greater than `time`. A handler that advances `stimecmp` and returns at once may see one spurious timer interrupt, because STIP falls only eventually. S-mode may access `stimecmp` only when M-mode has set `menvcfg`.STCE; otherwise the access raises an illegal-instruction exception. Under Sstc an SBI `set_timer` call keeps working (the SEE uses `stimecmp` itself). The supervisor cannot read `menvcfg`; it learns of Sstc from the DT `riscv,isa-extensions` string `"sstc"` (see the Linux bindings entry).
- `sie` (`0x104`) and `sip` (`0x144`): SSIE/SSIP bit 1, STIE/STIP bit 5, SEIE/SEIP bit 9, LCOFIE/LCOFIP bit 13 (from the two figures). STIP and SEIP are read-only in `sip`; SSIP is writable. Every `sie`/`sip` bit is WARL, so software can find the implemented interrupts by writing ones to `sie` and reading it back.
- `scause` interrupt codes: 1 supervisor software, 5 supervisor timer, 9 supervisor external, 13 counter overflow (with the top bit set).
- `sstatus`.FS (bits 14:13) and `mstatus`.FS share this encoding: 0 Off, 1 Initial, 2 Clean, 3 Dirty. When FS is Off, any instruction that reads or writes FP state (f0–f31, `fcsr`) raises an illegal-instruction exception. A context save need only store the FP registers when FS is Dirty and may then set it to Clean; a restore loads them only when Clean and, when Initial, must set them to a constant (for example zero) "to avoid a security hole". FP instructions set FS to Dirty in any privilege mode. SD (bit 63 of `sstatus` on RV64) summarises whether FS, VS or XS is Dirty.
- `fcsr` is CSR `0x003` (`frm` `0x002`, `fflags` `0x001`); `time` is `0xC01`.

**Extract, for the kernel heap (`Core/Rt/MethodTable.cs`, `Core/Rt/Allocation.cs`):**
- `MethodTable` (`inc/MethodTable.h`) begins `uint32 m_uFlags` (its low 16 bits are the component size when bit 31, `HasComponentSizeFlag`, is set) and `uint32 m_uBaseSize`.
- `ObjectLayout.h`: an object reference points at the `MethodTable` pointer; the `ObjHeader` is at reference − 8 (`SYNC_BLOCK_SKEW`). `String::BaseSize` is `sizeof(ObjHeader) + offsetof(m_FirstChar) + ComponentSize`, so base sizes include the header.
- `portable.cpp`: `RhpNewFast(MethodTable*)` takes `BaseSize` bytes and sets the `MethodTable`; `RhpNewArrayFast(MethodTable*, intptr_t numElements)` takes `BaseSize + n × ComponentSize` rounded up to `sizeof(uintptr_t)` and sets the length (a `uint32` after the `MethodTable` pointer). A negative count is an error.

## ILCompiler (NativeAOT) 7.0.0 source

- **What:** one ILCompiler source file from `dotnet/runtime`, MIT licence (the notice is kept in the file).
- **Version:** tag `v7.0.0`. Retrieved 2026-12-16.
- **Archived:** `research/sources/dotnet-runtime-v7.0.0/InterfaceDispatchCellNode.cs`
- **Origin:** `https://github.com/dotnet/runtime/blob/v7.0.0/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/InterfaceDispatchCellNode.cs`

**Extract, for comparing interface dispatch with .NET 11 (`docs/toolchain.md`, "Runtime helpers"):**
- In ILC 7 each interface dispatch cell is initialised with a pointer to the native symbol `RhpInitialDynamicInterfaceDispatch`, and the call site calls through the cell. The runtime rewrites the cell to a cached resolver after the first call. ILC 11 has no such node: the call site calls `RhpInterfaceDispatch` directly and the cell is zero-filled `.bss` (see the 11.0.0 entry).

## MOOS kernel at commit 6dc9964

- **What:** an x64 hobby kernel written in C# with NativeAOT, public domain (Unlicense; `LICENSE` archived with the files).
- **Version:** commit `6dc9964fb030b1c0b107c0a2da8b69bacb2716c2` of `nifanfa/MOOS`. It pins `Microsoft.DotNet.ILCompiler` `7.0.0-alpha.1.22074.1`. Retrieved 2026-12-16.
- **Archived:** `research/sources/moos-6dc9964/` (`StartupCodeHelpers.cs`, `MOOS.csproj`, `LICENSE`)
- **Origin:** `https://github.com/nifanfa/MOOS/tree/6dc9964fb030b1c0b107c0a2da8b69bacb2716c2` (`Corlib/Internal/Runtime/CompilerHelpers/StartupCodeHelpers.cs`, `MOOS/MOOS.csproj`).

**Extract, for the runtime helpers task (M3, #17) and the comparison in `docs/toolchain.md`:**
- MOOS implements its native helpers in C# as `[RuntimeExport]` methods in one class: `RhpNewFast`, `RhpNewArray`, `RhpAssignRef`, `RhpByRefAssignRef`, `RhpCheckedAssignRef`, `RhpStelemRef`, `RhpReversePInvoke`/`Return` (and their `2`-suffixed variants), `RhpPInvoke`/`Return`, `RhpFallbackFailFast`, `memset`, `memcpy`, and Windows-only names such as `__imp_GetCurrentThreadId`. DotKernel can follow the same pattern for helpers that need no special calling convention.
- MOOS exports no interface-dispatch symbol at all, neither `RhpInitialDynamicInterfaceDispatch` nor `RhpInterfaceDispatch`. Its kernel therefore cannot depend on interface calls that ILC does not devirtualise, so it is no guide for that helper.
- Not archived: `MichalStrehovsky/zerosharp`. The repository carries no licence, so its code cannot be redistributed here.

## Limine boot protocol specification

- **What:** `PROTOCOL.md` from the `limine-protocol` repository, 0BSD licence (`LICENSE` kept beside it).
- **Version:** commit `877c2d4c50e170575f8b8e7fbf7b8fa89b1dc157` (2026-11-14), the protocol Limine 12.11.3 implements. Retrieved 2026-12-16.
- **Archived:** `research/sources/limine-protocol-877c2d4/`
- **Origin:** `https://github.com/limine-bootloader/limine-protocol/blob/877c2d4c50e170575f8b8e7fbf7b8fa89b1dc157/PROTOCOL.md`

**Extract, for the entry stubs and `Hal/Common/Limine` (`docs/toolchain.md`, "Limine"):**
- Requests sit in the kernel image between a start marker (four quads) and an end marker (two quads). The base revision tag is three quads, `{0xf9562b2d5c95a6c8, 0x6a7b384944536bdc, <revision>}`. Limine sets the third quad to 0 when it supports the requested revision, and writes the revision it loaded with into the second.
- The executable command line request has id `{0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x4b161536e598651e, 0xb390ad4a2f1f303a}`; its response holds a revision and a pointer to a NUL-terminated string.
- From base revision 1, TTBR0 (aarch64) and the lower half are the kernel's. From base revision 3, the higher-half direct map covers only memory-map entries, so no MMIO is mapped.
- aarch64 entry: MMU on, 4 KiB granule, 4-level paging unless a paging-mode request says otherwise, EL1 or EL2 with VHE, interrupts masked, `CPACR_EL1 = 0`. `MAIR_EL1` Attr0 is write-back memory and Attr1 the framebuffer type; the other attributes are unused.
- Entry stack on every architecture: the top of a stack in bootloader-reclaimable memory, at least 64 KiB unless the Stack Size request asks for more. On x86-64 an invalid return address of 0 is pushed first.

## Limine 12.11.3 configuration reference

- **What:** `CONFIG.md` from the Limine repository, BSD-2-Clause licence (`COPYING` kept beside it).
- **Version:** tag `v12.11.3`, matching the pinned binary release. Retrieved 2026-12-16.
- **Archived:** `research/sources/limine-v12.11.3/`
- **Origin:** `https://github.com/limine-bootloader/limine/blob/v12.11.3/CONFIG.md`

**Extract, for `build/limine.conf.in` and `build/lib/image.sh`:**
- On UEFI, Limine looks for `limine.conf` in the directory it was loaded from first, so `/EFI/BOOT/limine.conf` sits beside `BOOTX64.EFI` and `BOOTAA64.EFI`.
- The built-in macro `${ARCH}` expands to `x86-64`, `aarch64` or `riscv64` (also `ia-32` and `loongarch64`). One entry with `path: boot():/boot/${ARCH}/kernel.elf` serves every architecture.
- `timeout: 0` boots the default entry at once. `protocol: limine`, `path:` and `cmdline:` are per-entry options.

## dotnet/runtime 11.0.1: the runtime helpers

- **What:** NativeAOT runtime and ILC source files from `dotnet/runtime`, MIT licence (the notice is kept in each file; `LICENSE.TXT` beside them).
- **Version:** tag `v11.0.1`, commit `ee358105ac01d75539f3b08a5afd8230664af4ff`, the pinned ILCompiler. Retrieved 2026-12-16.
- **Archived:** `research/sources/dotnet-runtime-v11.0.1/`. The three `DispatchResolve.<arch>.S` and `WriteBarriers.<arch>.S` files are renamed with their architecture.
- **Origin:** `https://github.com/dotnet/runtime/tree/v11.0.1/src/coreclr`:
  - `nativeaot/Runtime.Base/src/System/Runtime/`: `TypeCast.cs`, `DispatchResolve.cs`, `CachedInterfaceDispatch.cs`, `RuntimeExports.cs`;
  - `nativeaot/Common/src/Internal/Runtime/`: `MethodTable.cs`, `CompilerHelpers/StartupCodeHelpers.cs`, `TypeLoader/ExternalReferencesTable.cs`;
  - `nativeaot/System.Private.CoreLib/src/`: `Internal/Runtime/Dispatch.cs`, `System/Runtime/CompilerServices/ClassConstructorRunner.cs`;
  - `nativeaot/Runtime/`: `TypeManager.cpp`, `TypeManager.h`, `<arch>/DispatchResolve.S`;
  - `runtime/<arch>/WriteBarriers.S`;
  - `tools/Common/Internal/Runtime/`: `MethodTable.Constants.cs`, `ModuleHeaders.cs`, `MetadataBlob.cs`, `RuntimeConstants.cs`, `EETypeBuilderHelpers.cs`;
  - `tools/Common/Internal/NativeFormat/`: `NativeFormatReader.cs`, `NativeFormatReader.Primitives.cs`, `NativeFormatWriter.cs`;
  - `tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/`: `DispatchCellNode.cs`, `InterfaceDispatchCellInfoSectionNode.cs`.

**Extract, for the kernel's runtime helpers (`Core/Rt`, `Hal/<Arch>/RuntimeStubs.S`; `docs/toolchain.md` "Runtime helpers"):**
- **MethodTable:** a 24-byte header `{ uint flags, uint base size, related type, ushort vtable slots, ushort interfaces, uint hash }`, the vtable, the interface map (absolute pointers), then optional fields as 32-bit relative pointers in a fixed order: type manager, writable data, dispatch map (if `HasDispatchMap`, 0x40000), finalizer, sealed vtable (if 0x400000), generic definition and composition (if `IsGeneric`, 0x2000000). The element type is bits 26–30, the kind bits 16–17 (parameterized = 0x20000), generic variance 0x800000. The extra flags in the low 16 bits (when there is no component size) hold the value-type padding (bits 5–7) and log2 of the `Nullable` value offset (bits 8–10).
- **Dispatch map:** four `ushort` counts (standard, default, standard static, default static), then 6-byte entries `{ interface index, interface slot, implementation slot }`. `FindInterfaceMethodImplementationTarget` searches the type and its bases, standard entries first, then default ones; a slot below the vtable size is read from the object's own vtable, a higher one from the matching type's sealed vtable; `0xFFFE` is a diamond and `0xFFFF` a reabstraction.
- **Interface dispatch in .NET 11:** a 16-byte cell `{ cached MethodTable, cached target }` per call site (section 210), with `this` in the first argument register and the cell in `r11`/`x11`/`t5`. On a miss, `Dispatch.ResolveDispatch` takes the cell's index into the NativeFormat array of section 209 (an entry only every 100 cells, the lookup walking back) for an index into the native references blob (section 300 + 31, relative pointers) and the slot. `RhpDispatchResolve` takes the cell in the second argument register and returns the target; it serves generic virtual method cells (section 215).
- **Module header:** `ReadyToRunHeader` `{ 'RTR', major 26, minor, flags, ushort section count, byte entry size 16, byte entry type }`, then rows `{ int32 id, int32 length, pointer start }`.
- **Casting** (`AreTypesAssignableInternalUncached`), **boxing** (`RhBox`, `RhUnbox2`, `RhUnboxNullable`, `UnboxAnyTypeCompare`) and **GC static bases** (`InitializeStatics`: cells whose relative pointer has bit 0 set get an object, with bit 1 also the preinitialised contents copied in) as `docs/toolchain.md` describes.
- **Write barriers:** registers and names per architecture, as in `.learnings/write-barrier-names-and-registers-differ-per-architecture.md`.
- **`EETypeBuilderHelpers.ComputeFlagsEx`** reads `Nullable<T>`'s field `value` by name.

## SipHash reference vectors

- **What:** `vectors.h` from the SipHash reference implementation by Aumasson and Bernstein, offered under CC0 1.0, MIT or Apache-2.0 with LLVM exception; archived under CC0 (`LICENSE_CC0` beside it).
- **Version:** commit `32d067603b93b47828700880649198e0bfbbcffa`. Retrieved 2026-12-16.
- **Archived:** `research/sources/siphash-32d0676/`
- **Origin:** `https://github.com/veorq/SipHash/blob/32d067603b93b47828700880649198e0bfbbcffa/vectors.h`

**Extract:** `vectors_sip64` holds the 64 SipHash-2-4 outputs for key `00 01 … 0f` and messages `00 01 … (n − 1)`, n = 0 to 63, as bytes; `tests/Host/SipHash24Tests.cs` holds them as little-endian 64-bit values. The first, for the empty message, is `0x726FDB47DD0E0E31`.

## ACPI table layouts (ACPICA 20260930 headers)

- **What:** the ACPI table definitions from ACPICA, the reference ACPI implementation: `actbl.h` (RSDP, RSDT/XSDT, table header, GAS, FADT), `actbl1.h` (GTDT, HPET), `actbl2.h` (MADT and every subtable), `actbl3.h` (SPCR) and `acconfig.h` (RSDP checksum lengths). Dual licence `BSD-3-Clause OR GPL-2.0-only` (SPDX line in each file; both licence texts kept beside them).
- **Version:** ACPICA release tag `20260930` (commit `e85aa3bebaae81ed1e6d163511ac7e1eafe732cf`). Its headers already carry ACPI 6.6 and 6.7 additions (RISC-V MADT types, GICv5). Retrieved 2026-12-17.
- **Archived:** `research/sources/acpica-20260930/`
- **Origin:** `https://github.com/acpica/acpica/tree/20260930/source/include`
- **Not archived: the ACPI specification itself.** `https://uefi.org/specs/ACPI/6.6/` and the 6.6 PDF answer HTTP 403 to non-browser clients, and no other official mirror was found. ACPICA's packed (`#pragma pack(1)`) structures are used instead as the primary source for layouts. Facts the headers do not state are marked "unverified" below.

**Extract, for M4 ACPI parsing (x64 MADT/FADT/HPET, arm64 MADT/GTDT/SPCR):** all offsets are bytes from the start of the structure, all fields little-endian and unaligned (the structures are packed).
- **RSDP** (36 bytes, no common header): `"RSD PTR "` 8@0; Checksum u8@8; OemId 6@9; Revision u8@15 (0 = ACPI 1.0, 2 = ACPI 2.0+); RsdtAddress u32@16; Length u32@20; XsdtAddress u64@24; ExtendedChecksum u8@32; reserved 3@33. The first 20 bytes sum to 0 mod 256 (`ACPI_RSDP_CHECKSUM_LENGTH`); with revision ≥ 2 all 36 bytes do too (`ACPI_RSDP_XCHECKSUM_LENGTH`). Legacy BIOS search (not needed under Limine): 16-byte steps through the EBDA (segment at physical `0x40E`, first 1 KiB) and `0xE0000`–`0xFFFFF`.
- **Common table header** (36 bytes): Signature 4@0, Length u32@4 (whole table), Revision u8@8, Checksum u8@9, OemId 6@10, OemTableId 8@16, OemRevision u32@24, CreatorId 4@28, CreatorRevision u32@32. All `Length` bytes of a table sum to 0 mod 256.
- **XSDT:** header, then `(Length − 36) / 8` u64 physical addresses from offset 36 (not 8-byte aligned). RSDT is the same with u32 entries.
- **Generic Address Structure** (12 bytes): SpaceId u8@0 (0 system memory, 1 system I/O), BitWidth u8@1, BitOffset u8@2, AccessWidth u8@3, Address u64@4. The AccessWidth encoding (1 byte, 2 word, 3 dword, 4 qword) is not in the headers: unverified, but QEMU writes 3 for a 32-bit UART register.
- **FADT** (`"FACP"`, 276 bytes at revision 6): SCI_INT u16@46, PM_TMR_BLK u32@76 (I/O port), PM_TMR_LEN u8@91 (4 when the timer exists), IAPC_BOOT_ARCH u16@109 (bit 0 LEGACY_DEVICES, bit 1 8042, bit 5 no CMOS RTC), Flags u32@112, ARM_BOOT_ARCH u16@129, minor revision u8@131, X_PM_TMR_BLK GAS@208. Flags bit 8 TMR_VAL_EXT (1 = 32-bit PM timer, 0 = 24-bit), bit 20 HW_REDUCED_ACPI (no fixed hardware, so no PM timer). The rule "use X_PM_TMR_BLK when its address is non-zero, else PM_TMR_BLK" is the usual ACPI reading but unverified here.
- **ACPI PM timer:** 3.579545 MHz (ICH9 datasheet `PM1_TMR`: 14.31818 MHz ÷ 4; QEMU `PM_TIMER_FREQUENCY 3579545`). 24-bit counter unless TMR_VAL_EXT; wraps every 2^24 / 3.579545 MHz ≈ 4.69 s (ICH9 says bit 22 falls every 2.3435 s).
- **MADT** (`"APIC"`): header; LocalInterruptControllerAddress u32@36 (xAPIC MMIO base); Flags u32@40 (bit 0 PCAT_COMPAT = dual 8259s present, must be masked); subtables from 44, each `{Type u8@0, Length u8@1}`. Walk by `Length`, never by struct size: structures grow between revisions.
  - Type 0 Processor Local APIC (8): ProcessorUid u8@2, ApicId u8@3, Flags u32@4. MADT flags for types 0 and 9: bit 0 Enabled, bit 1 Online Capable.
  - Type 1 I/O APIC (12): IoApicId u8@2, reserved u8@3, Address u32@4, GlobalSystemInterruptBase u32@8.
  - Type 2 Interrupt Source Override (10): Bus u8@2 (0 = ISA), Source u8@3 (ISA IRQ), GSI u32@4, MPS INTI flags u16@8.
  - MPS INTI flags (types 2, 3, 4, 0xA): bits 1:0 polarity 0 conforms to bus, 1 active high, 2 reserved, 3 active low; bits 3:2 trigger 0 conforms to bus, 1 edge, 2 reserved, 3 level. "Conforms" means ISA defaults (edge, active high); that default is standard practice, unverified here.
  - Type 3 NMI Source (8): Flags u16@2, GSI u32@4.
  - Type 4 Local APIC NMI (6): ProcessorUid u8@2, Flags u16@3, LINT# u8@5. Uid 0xFF meaning "all processors" is unverified (not in the headers).
  - Type 5 Local APIC Address Override (12): reserved u16@2, Address u64@4; replaces the 32-bit address at offset 36.
  - Type 9 Processor Local x2APIC (16): reserved u16@2, X2ApicId u32@4, Flags u32@8, ProcessorUid u32@12.
  - Type 0xA Local x2APIC NMI (12): Flags u16@2, ProcessorUid u32@4, LINT# u8@8, reserved 3@9.
  - Type 0xB GICC: reserved u16@2, CpuInterfaceNumber u32@4, Uid u32@8, Flags u32@12 (bit 0 Enabled, 1 performance IRQ mode, 2 VGIC maintenance IRQ mode, 3 online capable, 4 GICR non-coherent), ParkingProtocolVersion u32@16, PerformanceInterruptGsiv u32@20, ParkedAddress u64@24, PhysicalBaseAddress u64@32 (GICv2 GICC MMIO), GICV u64@40, GICH u64@48, VgicMaintenanceInterrupt u32@56, GICRBaseAddress u64@60 (this CPU's redistributor; 0 when the GICR structure is used), MPIDR u64@68, ProcessorPowerEfficiencyClass u8@76, reserved u8@77, SPE overflow GSIV u16@78; length 80 through ACPI 6.4. ACPI 6.5 adds TRBE GSIV u16@80 (length 82); ACPICA's ACPI 6.7 layout adds IAFFID u16@82 and IRS ID u32@84 for GICv5.
  - Type 0xC GICD (24): reserved u16@2, GicId u32@4, PhysicalBaseAddress u64@8, SystemVectorBase u32@16, GicVersion u8@20 (0 none: discover from hardware, 1 GICv1, 2 GICv2, 3 GICv3, 4 GICv4, 5 GICv5), reserved 3@21.
  - Type 0xD GIC MSI Frame (24): reserved u16@2, FrameId u32@4, PhysicalBaseAddress u64@8, Flags u32@16 (bit 0 SPI count/base override), SpiCount u16@20, SpiBase u16@22.
  - Type 0xE GICR (16): Flags u8@2 (bit 0 non-coherent), reserved u8@3, DiscoveryRangeBaseAddress u64@4, DiscoveryRangeLength u32@12. Walk the range by redistributor frames until `GICR_TYPER.Last` (see the GIC entry).
  - Type 0xF GIC ITS (20): Flags u8@2, reserved u8@3, GicItsId u32@4, PhysicalBaseAddress u64@8, reserved u32@16.
  - RISC-V (ACPICA types; in the ACPI 6.6 spec, which was not readable): 0x18 RINTC (36): Version u8@2, reserved u8@3, Flags u32@4, HartId u64@8, Uid u32@16, ExtIntcId u32@20, ImsicBaseAddress u64@24, ImsicSize u32@32. 0x19 IMSIC (16): Version@2, reserved@3, Flags u32@4, NumIds u16@8, NumGuestIds u16@10, GuestIndexBits u8@12, HartIndexBits u8@13, GroupIndexBits u8@14, GroupIndexShift u8@15. 0x1A APLIC (36): Version@2, AplicId u8@3, Flags u32@4, HardwareId 8@8, NumIdcs u16@16, NumSources u16@18, GsiBase u32@20, BaseAddress u64@24, Size u32@32. 0x1B PLIC (36): Version@2, PlicId u8@3, HardwareId 8@4, TotalExternalInterrupts u16@12, MaxPriority u16@14, Flags u32@16, Size u32@20, BaseAddress u64@24, GsiBase u32@32.
  - Other types (ACPICA): 6 I/O SAPIC, 7 Local SAPIC, 8 Platform Interrupt Source, 0x10 Multiprocessor Wakeup, 0x11–0x17 LoongArch, 0x1C–0x1E GICv5, 0x80–0xFF OEM. Skip unknown types.
- **GTDT** (`"GTDT"`): CntControlBase u64@36 (`0xFFFFFFFFFFFFFFFF` = none), reserved u32@44, Secure EL1 timer GSIV u32@48 / flags u32@52, Non-secure EL1 (physical) GSIV@56 / flags@60, Virtual EL1 GSIV@64 / flags@68, Non-secure EL2 (physical) GSIV@72 / flags@76, CntReadBase u64@80, PlatformTimerCount u32@88, PlatformTimerOffset u32@92; revision 3 adds Virtual EL2 GSIV u32@96 / flags u32@100 (0 = absent). Timer flags: bit 0 mode (1 edge, 0 level), bit 1 polarity (1 active low, 0 active high), bit 2 always-on. The bit meanings are confirmed by QEMU's GTDT builder comment ("0 … Level triggered", "0: Interrupt is Active high"); the GSIV is the GIC INTID itself (27 for the EL1 virtual timer on QEMU virt).
- **HPET table** (`"HPET"`, 56 bytes): EventTimerBlockId u32@36 (copy of the capabilities register's low 32 bits), BaseAddress GAS@40 (space 0, memory), HpetNumber u8@52, MinimumClockTick u16@53, PageProtection u8@55.
- **SPCR**: see the SPCR entry; ACPICA's `acpi_table_spcr` matches it (InterfaceType u8@36, SerialPort GAS@40, InterruptType u8@52, PcInterrupt u8@53, Interrupt u32@54).

## Serial Port Console Redirection (SPCR) and Debug Port (DBG2) tables

- **What:** Microsoft's SPCR specification and the DBG2 specification (whose Table 3 defines SPCR's interface types), from the `MicrosoftDocs/windows-driver-docs` repository. The repository licenses its documentation under CC-BY-4.0 (`LICENSE` kept beside the files), so the copies are committed. The patent notice in the SPCR text is kept as published.
- **Version:** SPCR revision 1.10 (table revision 4), DBG2 as of 2023-04-10, at repository commit `9200c269a81be4c37b92a989e67b0dc64833b7eb` (2026-12-11). Retrieved 2026-12-17.
- **Archived:** `research/sources/ms-windows-driver-docs-9200c26/`
- **Origin:** `https://github.com/MicrosoftDocs/windows-driver-docs/blob/9200c269a81be4c37b92a989e67b0dc64833b7eb/windows-driver-docs-pr/bringup/serial-port-console-redirection-table.md` and `…/bringup/acpi-debug-port-table.md` (published at `https://learn.microsoft.com/windows-hardware/drivers/bringup/serial-port-console-redirection-table`).

**Extract, for finding the console UART and its interrupt from ACPI (x64 COM1, arm64 PL011):**
- Layout: header (36); InterfaceType u8@36; reserved 3@37; BaseAddress GAS@40 (0 = redirection disabled); InterruptType u8@52; IRQ u8@53; GlobalSystemInterrupt u32@54; ConfiguredBaudRate u8@58 (0 as is, 3 9600, 4 19200, 6 57600, 7 115200); Parity@59; StopBits@60; FlowControl@61; TerminalType@62; Language@63; PCI DeviceId u16@64, VendorId u16@66 (0xFFFF if not PCI), Bus@68, Device@69, Function@70, PciFlags u32@71, Segment@75; UartClockFrequency u32@76 (revision ≥ 3, 0 = unknown); PreciseBaudRate u32@80, NamespaceStringLength u16@84, NamespaceStringOffset u16@86 (revision ≥ 4).
- InterfaceType: revision 1 has 0 = full 16550, 1 = 16450. Revision ≥ 2 uses the DBG2 serial subtypes: `0x0000` full 16550 (port I/O, x86), `0x0001` 16550 subset (DBGP rev 1), `0x0003` Arm PL011, `0x000D` (deprecated) Arm SBSA 32-bit-only generic UART, `0x000E` Arm SBSA generic UART, `0x0012` 16550-compatible with parameters from the GAS (recommended for MMIO 16550s), `0x0015` RISC-V SBI console.
- InterruptType bits: 0 dual-8259 IRQ (then IRQ u8@53 is valid: 2–7, 9–12, 14–15), 1 I/O APIC GSI, 2 I/O SAPIC GSI, 3 Arm GIC GSI, 4 RISC-V PLIC/APLIC GSI; 0 means polled only. A PC with both an 8259 and an I/O APIC sets bit 0 and bit 1. For a GIC, the GSI must be an SPI: never 0–31 or 1056–1119.
- COM1 example from the text: GAS `{1, 8, 0, 0, 0x3F8}` (system I/O, 8-bit). QEMU's arm virt SPCR (revision 2): type 3 (PL011), GAS memory 32-bit access size 3 at `0x09000000`, InterruptType bit 3, GSI 33.

## IA-PC HPET specification 1.0a

- **What:** Intel's IA-PC HPET (High Precision Event Timers) Specification, revision 1.0a, October 2004.
- **Version:** 1.0a. Retrieved 2026-12-17.
- **Archived:** `research/local/intel-hpet-1.0a/hpet-1.0a.pdf` (not committed: the licence does not permit redistribution)
- **Origin:** `https://www.intel.com/content/dam/www/public/us/en/documents/technical-specifications/software-developers-hpet-spec-1-0a.pdf`

**Extract, for calibrating the LAPIC timer and the clock fallback on x64:**
- Register block: 1 KiB of MMIO at the ACPI HPET table's BaseAddress. 32-bit accesses only to offsets ≡ 0 mod 4 within a register, 64-bit only to its start; never across a register; read-modify-write reserved bits.
- `0x000` General Capabilities and ID (RO, 64-bit): bits 63:32 COUNTER_CLK_PERIOD in femtoseconds (non-zero, ≤ `0x05F5E100` = 100 ns); 31:16 VENDOR_ID; 15 LEG_RT_CAP; 13 COUNT_SIZE_CAP (1 = 64-bit main counter, 0 = 32-bit); 12:8 NUM_TIM_CAP (number of the last timer, so timers = value + 1); 7:0 REV_ID (non-zero). Frequency = 10^15 / period Hz.
- `0x010` General Configuration: bit 0 ENABLE_CNF (0 halts the main counter and all timer interrupts; 1 runs it), bit 1 LEG_RT_CNF (legacy replacement: timer 0 → IRQ0 on 8259 / IRQ2 on the I/O APIC, timer 1 → IRQ8). Bits 15:8 belong to the manufacturer: preserve them.
- `0x020` General Interrupt Status: bit n Tn_INT_STS, write 1 to clear, meaningful only for level-triggered timers.
- `0x0F0` Main Counter Value (64-bit): write only while halted; a 32-bit counter reads 0 in the upper half; reads are monotonic. 32-bit software reading a 64-bit counter must handle rollover between the halves.
- Timer N at `0x100 + 0x20·N`: Configuration and Capability (bit 1 INT_TYPE 0 edge / 1 level, bit 2 INT_ENB, bit 3 TYPE periodic, bit 4 PER_INT_CAP, bit 5 SIZE_CAP, bit 6 VAL_SET, bit 8 32MODE, bits 13:9 INT_ROUTE, bit 14 FSB_EN, bit 15 FSB_INT_DEL_CAP, bits 63:32 INT_ROUTE_CAP); comparator at `0x108 + 0x20·N`; FSB route at `0x110 + 0x20·N`.
- Start/read for calibration: read the period; clear ENABLE_CNF; optionally write 0 to `0x0F0`; set ENABLE_CNF; read `0x0F0`. HPET interrupts are active high.
- Erratum in the spec: its driver steps say "Set the Overall Enable bit (Offset 04h, bit 0)"; the register map puts ENABLE_CNF at offset `0x10`, bit 0, which QEMU also uses (`HPET_CFG 0x010`).
- ACPI HPET table layout: in the ACPICA entry.

## Intel 64 and IA-32 SDM, revision 093 (September 2026)

- **What:** Intel 64 and IA-32 Architectures Software Developer's Manual, combined Volume 1 (253665-093US), combined Volume 2 (325383-093US) and combined Volume 3 (325384-093US).
- **Version:** 093, September 2026. Retrieved 2026-12-17.
- **Archived:** `research/local/intel-sdm-093/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://cdrdv2.intel.com/v1/dl/getContent/671436` (Vol. 1), `…/671110` (Vol. 2), `…/671447` (Vol. 3), from `https://www.intel.com/content/www/us/en/developer/articles/technical/intel-sdm.html`.

**Extract, for the x64 LAPIC/x2APIC, the TSC clock and FP/SIMD save (Vol. 3A ch. 13, Vol. 3B §20.17, Vol. 1 ch. 13 and ch. 21, Vol. 2A FXSAVE):**
- **IA32_APIC_BASE** (MSR `0x1B`): bit 8 BSP, bit 10 EXTD (x2APIC mode), bit 11 EN (global enable), bits MAXPHYADDR−1:12 base (reset `0xFEE00000`). EN/EXTD: 00 disabled, 01 invalid, 10 xAPIC, 11 x2APIC. Leaving x2APIC requires writing EN = EXTD = 0; writing EN = 1, EXTD = 0 from x2APIC mode raises #GP.
- **xAPIC MMIO** (4 KiB page, every register 16-byte aligned, 32-bit accesses only; FP/SSE accesses or touching bytes 4–15 of a register are undefined; map uncached): `0x020` ID (bits 31:24), `0x030` Version (bits 7:0 version, 23:16 max LVT entry, bit 24 EOI-broadcast suppression supported), `0x080` TPR, `0x0A0` PPR, `0x0B0` EOI (write 0), `0x0D0` LDR, `0x0E0` DFR, `0x0F0` SVR, `0x100`–`0x170` ISR, `0x180`–`0x1F0` TMR, `0x200`–`0x270` IRR, `0x280` ESR, `0x2F0` LVT CMCI, `0x300`/`0x310` ICR low/high, `0x320` LVT Timer, `0x330` LVT Thermal, `0x340` LVT Perf, `0x350` LVT LINT0, `0x360` LVT LINT1, `0x370` LVT Error, `0x380` Initial Count, `0x390` Current Count, `0x3E0` Divide Configuration.
- **x2APIC:** CPUID.01H:ECX[21]. MSR = `0x800 + (MMIO offset >> 4)` (ID `0x802`, Version `0x803`, TPR `0x808`, EOI `0x80B`, SVR `0x80F`, ESR `0x828`, ICR `0x830` as one 64-bit MSR, LVT Timer `0x832`, LINT0 `0x835`, LINT1 `0x836`, Error `0x837`, Initial Count `0x838`, Current Count `0x839`, DCR `0x83E`, SELF IPI `0x83F`). No DFR (`0x80E`) and no `0x831`; reserved MSRs and writing reserved bits raise #GP. EOI and ESR: WRMSR of a non-zero value raises #GP, so write 0. WRMSR to x2APIC MSRs is not serializing: put `MFENCE; LFENCE` (or a serializing instruction) before it when earlier stores must be visible first. The x2APIC ID is 32-bit (`0x802`).
- **SVR:** bits 7:0 spurious vector, bit 8 APIC software enable, bit 9 focus checking disable, bit 12 EOI-broadcast suppression; reset `0x000000FF`. A spurious-vector interrupt must not be followed by EOI; never program an LVT or I/O APIC entry with the spurious vector.
- **LVT entry:** bits 7:0 vector, 10:8 delivery mode (000 fixed, 010 SMI, 100 NMI, 101 INIT, 111 ExtINT), bit 12 delivery status (RO), bit 13 polarity (0 high), bit 14 remote IRR (RO), bit 15 trigger (0 edge), bit 16 mask (1 = masked; reset value `0x00010000`), bits 18:17 timer mode (00 one-shot, 01 periodic, 10 TSC-deadline). Vectors 0–15 are illegal; LINT1 must be edge.
- **Timer:** DCR bits 0, 1, 3: 000 ÷2, 001 ÷4, 010 ÷8, 011 ÷16, 100 ÷32, 101 ÷64, 110 ÷128, 111 ÷1. Writing Initial Count starts the timer (writing the LVT alone does not); writing 0 stops it. The timer runs at the bus clock or the core crystal clock (CPUID 15H) ÷ DCR; it may stop in deep C-states unless CPUID.06H:EAX[2] (ARAT).
- **TSC-deadline:** CPUID.01H:ECX[24]; LVT mode 10b; IA32_TSC_DEADLINE MSR `0x6E0`; a non-zero write arms, 0 disarms, the timer fires when TSC ≥ deadline and clears the MSR. In xAPIC mode put `MFENCE` between the MMIO LVT write and the WRMSR; x2APIC needs none.
- **TSC:** invariant TSC is CPUID.80000007H:EDX[8]; it runs at a constant rate in all ACPI P-, C- and T-states, so the OS may use it for wall-clock time. RDTSC is not serializing. TSC MSR `0x10`. CPUID 15H: EAX denominator, EBX numerator (0 = not enumerated), ECX crystal Hz (0 = not enumerated); TSC Hz = ECX × EBX / EAX. CPUID 16H: EAX[15:0] base MHz, EBX[15:0] max MHz; for display only, "should not be used for any other purpose".
- **FXSAVE/FXRSTOR:** 512-byte area, 16-byte aligned (else #GP). Layout: FCW@0, FSW@2, FTW@4, FOP@6, FIP@8, FDP@16, MXCSR@24, MXCSR_MASK@28, ST0–ST7/MM0–7 at 32 + 16·i, XMM0–15 at 160 + 16·i; bytes 464–511 are for software. Use FXSAVE64 (REX.W) in 64-bit mode for 64-bit FIP/FDP. Requires CR4.OSFXSR (bit 9); CR4.OSXMMEXCPT is bit 10.
- **MXCSR:** bits 0–5 flags (IE, DE, ZE, OE, UE, PE), bit 6 DAZ, bits 7–12 masks, 14:13 rounding, bit 15 FTZ; reset `0x1F80`. Loading a bit not set in MXCSR_MASK raises #GP.
- **XSAVE:** CPUID.01H:ECX[26] XSAVE, ECX[27] OSXSAVE; enable with CR4.OSXSAVE (bit 18), then XSETBV ECX=0 writes XCR0 (bit 0 x87 always 1; bit 1 SSE; bit 2 AVX, which needs bit 1). CPUID 0DH.0: EDX:EAX supported user components; EBX size for the current XCR0; ECX size for all supported. CPUID 0DH.1: EAX[0] XSAVEOPT, EAX[1] XSAVEC and compacted XRSTOR, EAX[2] XGETBV ECX=1, EAX[3] XSAVES/XRSTORS/IA32_XSS; EBX compacted size. CPUID 0DH.i (i ≥ 2): EAX size, EBX standard-format offset, ECX[1] 64-byte alignment in compacted format.
- **XSAVE area:** 64-byte aligned (else #GP); legacy region 0–511 (FXSAVE layout); header 512–575 (XSTATE_BV @512, XCOMP_BV @520, bit 63 = compacted; bytes 528–575 must be 0); extended region from 576. XSAVE/XRSTOR take the instruction mask in EDX:EAX; RFBM = mask AND XCR0. Standard XRSTOR raises #GP if XSTATE_BV sets a bit not in XCR0 or header bytes 8–23 are non-zero; components with RFBM = 1 and XSTATE_BV = 0 are set to their initial state. A fresh context can therefore be an all-zero area with valid MXCSR, or XRSTOR from a zeroed header. Standard XRSTOR loads MXCSR when RFBM[1] or RFBM[2] is set; compacted XRSTOR with XSTATE_BV[1] = 0 sets MXCSR to `0x1F80`.
- **XSAVEOPT** may skip components it tracks as unmodified since the last XRSTOR from the same linear address (XRSTOR_INFO records CPL, VMX non-root, the area's linear address and XCOMP_BV), so a reused save-area address is a hazard for it.

## Intel ICH9 datasheet, 82093AA I/O APIC and 8259A PIC datasheets

- **What:** Intel I/O Controller Hub 9 (ICH9) Family Datasheet, document 316972-004 (August 2008), which documents the 8259 PIC, 8254 PIT, port 61h, I/O APIC and ACPI PM timer of the chipset QEMU q35 emulates; Intel 82093AA I/O APIC datasheet, order 290566-001 (May 1996); Intel 8259A PIC datasheet, order 231468-003 (December 1988).
- **Version:** as given. Retrieved 2026-12-17.
- **Archived:** `research/local/intel-ich9-316972-004/`, `research/local/intel-82093aa-290566-001/`, `research/local/intel-8259a-231468-003/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://www.intel.com/content/dam/doc/datasheet/io-controller-hub-9-datasheet.pdf`. Intel's own URLs for the 82093AA (`https://www.intel.com/design/chipsets/datashts/29056601.pdf`) and 8259A now redirect to an HTML page, so those two are copies of the Intel PDFs from MIT's course reading list: `https://pdos.csail.mit.edu/6.828/2018/readings/ia32/ioapic.pdf` and `https://pdos.csail.mit.edu/6.828/2018/readings/hardware/8259A.pdf`.

**Extract, for masking the legacy PIC, programming the I/O APIC and the PIT calibration fallback:**
- **8259 ports:** master command `0x20`, data `0x21`; slave command `0xA0`, data `0xA1`; ELCR edge/level at `0x4D0`/`0x4D1`. Remap and mask: ICW1 `0x11` to `0x20` and `0xA0` (bit 4 = ICW1, bit 0 = ICW4 needed, bit 1 = 0 cascade); ICW2 vector base (bits 7:3) to `0x21` and `0xA1`; ICW3 `0x04` to `0x21` (slave on IRQ2), `0x02` to `0xA1` (slave ID 2); ICW4 `0x01` (8086 mode, normal EOI) to both; then OCW1 `0xFF` to `0x21` and `0xA1` masks every line (masking IRQ2 also masks the slave). ICW1 itself clears the mask register, so the masks go last. Remap first, so a spurious interrupt cannot land on an exception vector: the 8259A raises a "default IR7" (no ISR bit set) if an IR line drops before the first INTA; the slave's equivalent is IRQ15. Non-specific EOI = OCW2 `0x20`.
- **8254 PIT:** counters at `0x40`–`0x42`, control word at `0x43`: bits 7:6 counter (11 = read-back), 5:4 access (00 latch, 01 LSB, 10 MSB, 11 LSB then MSB), 3:1 mode (000 mode 0 "out signal on end of count", 001 one-shot, x10 rate generator, x11 square wave, 100/101 strobes), bit 0 BCD. Input clock 1.193 MHz, period 838 ns (ICH9 text; 1.193182 MHz = 14.31818 MHz ÷ 12 is derived, not stated). Write the control word before the count; send the count's bytes in the declared order.
- **Port `0x61`** (NMI_SC): bit 0 TIM_CNT2_EN (gate for counter 2), bit 1 SPKR_DAT_EN, bit 5 TMR2_OUT_STS (counter 2 OUT, read-only). Bits 7:4 are read-only status and must be written as 0. Polled calibration: set bit 0, clear bit 1, control word `0xB0` (counter 2, LSB/MSB, mode 0, binary), write the count to `0x42`, then poll bit 5. That OUT rises at terminal count in mode 0 comes from the 8254 datasheet, which was not archived: unverified here.
- **I/O APIC:** IOREGSEL (index, bits 7:0) at base + `0x00`, IOWIN (32-bit data) at base + `0x10`; ICH9 adds an EOI register at base + `0x40` (write the vector to clear Remote IRR). Default base `0xFEC00000`. Indirect registers: `0x00` ID (bits 27:24), `0x01` Version (bits 7:0 version, 23:16 maximum redirection entry = pins − 1), `0x10 + 2n` / `0x11 + 2n` redirection entry n low / high. Entry: bits 7:0 vector, 10:8 delivery mode (000 fixed, 001 lowest priority, 010 SMI, 100 NMI, 101 INIT, 111 ExtINT), bit 11 destination mode (0 physical), bit 12 delivery status (RO), bit 13 polarity (0 high, 1 low), bit 14 remote IRR (RO), bit 15 trigger (0 edge, 1 level), bit 16 mask, bits 63:56 destination (physical mode: APIC ID; 82093AA uses bits 59:56 only); ICH9 bits 55:48 extended destination ID (RO). Access one dword at a time; write the high half before unmasking in the low half (ordering is a practice, unverified).
- **ACPI PM timer (ICH9 PM1_TMR):** PMBASE + 8, 24-bit TMR_VAL at 3.579545 MHz; bit 22 falling sets TMROF_STS every 2.3435 s.

## TI PC16550D UART datasheet

- **What:** Texas Instruments PC16550D Universal Asynchronous Receiver/Transmitter with FIFOs, SNLS378C (June 1995, revised May 2015).
- **Version:** SNLS378C. Retrieved 2026-12-17.
- **Archived:** `research/local/ti-pc16550d-snls378c/` (not committed: the licence does not permit redistribution)
- **Origin:** TI's own `https://www.ti.com/lit/ds/symlink/pc16550d.pdf` returned 404 to automated requests; the archived file is the TI-produced Rev. C PDF from `https://www.cs.unc.edu/~porter/courses/comp630/ref/PC16550D.pdf`.

**Extract, for COM1 and the riscv64 NS16550A receive interrupt:**
- Registers (offset × `reg-shift` on DT systems; COM1 at I/O `0x3F8`): 0 RBR (read) / THR (write) with LCR.DLAB = 0, DLL with DLAB = 1; 1 IER with DLAB = 0, DLM with DLAB = 1; 2 IIR (read) / FCR (write); 3 LCR (bit 7 DLAB); 4 MCR; 5 LSR; 6 MSR; 7 SCR. (The datasheet's Table 2 lists MCR as A2..A0 = 000; the register summary and every PC put it at offset 4: the table is a typo.)
- IER: bit 0 ERBFI received data available (and, in FIFO mode, character timeout), bit 1 ETBEI, bit 2 ELSI line status, bit 3 EDSSI modem status.
- IIR: bit 0 = 0 when an interrupt is pending. Bits 3:1 (bit 3 FIFO mode only): 011 receiver line status (highest; cleared by reading LSR), 010 received data available (cleared by reading RBR until below the trigger level), 110 character timeout (no FIFO activity for 4 character times with at least one byte; cleared by reading RBR), 001 THR empty, 000 modem status (cleared by reading MSR). Bits 7:6 set when FIFOs are enabled.
- FCR: bit 0 enable FIFOs (must be 1 when writing the other bits), bit 1 clear RX FIFO, bit 2 clear TX FIFO, bit 3 DMA mode, bits 7:6 RX trigger 00 = 1, 01 = 4, 10 = 8, 11 = 14 bytes.
- MCR: bit 0 DTR, bit 1 RTS, bit 2 OUT1, bit 3 OUT2, bit 4 loopback. The datasheet calls OUT2 a user-designated output only; that PC boards gate the COM IRQ line with OUT2 is a platform convention not stated in any archived source (unverified). QEMU's 16550 does not gate on OUT2 and resets MCR to OUT2 set (`hw/char/serial.c`). Set it anyway on x64.
- LSR: bit 0 DR (data ready), 1 OE, 2 PE, 3 FE, 4 BI, 5 THRE, 6 TEMT, 7 error in RX FIFO.

## Arm GIC architecture specifications (GICv3/v4 and GICv2)

- **What:** Arm Generic Interrupt Controller Architecture Specification, GIC architecture versions 3 and 4 (IHI 0069, issue H.c, "GICv3.3 and v4.2", published 2026-12-15); ARM Generic Interrupt Controller Architecture Specification version 2.0 (IHI 0048B.b, 2013, republished 2020-06-30). Both non-confidential Arm documents.
- **Version:** IHI0069H.c; IHI0048B.b. Retrieved 2026-12-17.
- **Archived:** `research/local/arm-gic-v3-v4-ihi0069hc/`, `research/local/arm-gic-v2-ihi0048bb/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://developer.arm.com/documentation/ihi0069/hc` (PDF via `https://documentation-service.arm.com/static/6b21a2f9a1e90e2fe4c5472a`); `https://developer.arm.com/documentation/ihi0048/bb` (PDF via `https://documentation-service.arm.com/static/5f8ff196f86e16515cdbf969`).

**Extract, for the arm64 GIC driver (GICv2 and GICv3, ACPI or DT):**
- INTIDs: 0–15 SGI, 16–31 PPI, 32–1019 SPI, 1020–1023 special (1023 = spurious, no interrupt pending), 1056–1119 extended PPI and 4096–5119 extended SPI (GICv3.1), 8192+ LPI. Version from `GICD_PIDR2` (offset `0xFFE8`) bits 7:4: 1 GICv1, 2 GICv2, 3 GICv3, 4 GICv4 (same field in `GICR_PIDR2`).
- **Distributor (both versions):** `0x000` CTLR, `0x004` TYPER, `0x008` IIDR, `0x080` IGROUPR<n>, `0x100` ISENABLER<n>, `0x180` ICENABLER<n>, `0x200` ISPENDR, `0x280` ICPENDR, `0x300` ISACTIVER, `0x380` ICACTIVER, `0x400` IPRIORITYR<n> (one byte per INTID, byte-accessible), `0x800` ITARGETSR<n> (GICv2 and GICv3 without affinity routing; one byte per INTID, a CPU bit mask; 0–31 read-only), `0xC00` ICFGR<n> (2 bits per INTID; bit 2x+1: 0 level, 1 edge), `0xF00` SGIR (GICv2). GICv3 adds `0x6100`–`0x7FD8` IROUTER<n> at `0x6000 + 8n` for SPIs (bits 39:32 Aff3, 31 Interrupt_Routing_Mode (1 = any PE), 23:16 Aff2, 15:8 Aff1, 7:0 Aff0).
- `GICD_TYPER`: ITLinesNumber bits 4:0, max SPI INTID = 32·(N+1) − 1; CPUNumber 7:5; SecurityExtn bit 10; ESPI bit 8; IDbits 23:19.
- `GICD_CTLR` GICv3: with a single Security state (DS = 1): bit 0 EnableGrp0, bit 1 EnableGrp1, bit 4 ARE, bit 6 DS, bit 31 RWP (write pending: poll until 0 after changing CTLR or ICENABLER). Non-secure view with two Security states: bit 0 EnableGrp1 (when ARE_NS = 0), bit 1 EnableGrp1A, bit 4 ARE_NS, bit 31 RWP. Secure view: 0 EnableGrp0, 1 EnableGrp1NS, 2 EnableGrp1S, 4 ARE_S, 5 ARE_NS, 6 DS, 7 E1NWF.
- `GICD_CTLR`/`GICC_CTLR` GICv2 without Security Extensions (or Secure copy): bit 0 EnableGrp0, bit 1 EnableGrp1; GICC_CTLR bit 3 FIQEn (0 = Group 0 signalled as IRQ), bit 4 CBPR, bit 9 EOImode. Non-secure GICC_CTLR: bit 0 EnableGrp1, bit 9 EOImodeNS.
- **GICv2 CPU interface (MMIO):** `0x00` CTLR, `0x04` PMR, `0x08` BPR, `0x0C` IAR (bits 9:0 INTID, 12:10 source CPU for SGIs), `0x10` EOIR, `0x14` RPR, `0x18` HPPIR, `0x1C` ABPR, `0x20` AIAR, `0x24` AEOIR, `0xFC` IIDR, `0x1000` DIR. IAR reads 1023 when nothing is pending or the interface is disabled.
- **GICv3 Redistributor:** one per PE; frames RD_base (64 KiB) then SGI_base (64 KiB), plus VLPI_base and a reserved frame in GICv4 (`GICR_TYPER.VLPIS` = 1), so the stride is `0x20000` or `0x40000`, unless DT `redistributor-stride` says otherwise. RD_base: `0x0000` CTLR, `0x0004` IIDR, `0x0008` TYPER (64-bit: Aff3–Aff0 in bits 63:32 for matching against MPIDR, Processor_Number 23:8, bit 4 Last = last redistributor in this region, bit 1 VLPIS, bit 0 PLPIS), `0x0014` WAKER (bit 1 ProcessorSleep, bit 2 ChildrenAsleep: to bring a PE's redistributor up, clear ProcessorSleep and wait until ChildrenAsleep reads 0), `0xFFE8` PIDR2. SGI_base: `0x0080` IGROUPR0, `0x0100` ISENABLER0, `0x0180` ICENABLER0, `0x0200` ISPENDR0, `0x0280` ICPENDR0, `0x0300` ISACTIVER0, `0x0380` ICACTIVER0, `0x0400`–`0x041C` IPRIORITYR (SGI/PPI), `0x0C00` ICFGR0 (SGI), `0x0C04` ICFGR1 (PPI). PPIs (timer, INTID 27) are enabled here, not in the distributor.
- **GICv3 CPU interface system registers** (from Arm's register pages, `S<op0>_<op1>_C<CRn>_C<CRm>_<op2>`): ICC_SRE_EL1 `S3_0_C12_C12_5` (bit 0 SRE: 1 = use system registers; bits 1 DFB, 2 DIB), ICC_PMR_EL1 `S3_0_C4_C6_0` (bits 7:0 priority mask; `0xFF` lets all through), ICC_IGRPEN1_EL1 `S3_0_C12_C12_7` (bit 0 Enable), ICC_IAR1_EL1 `S3_0_C12_C12_0` (INTID bits 23:0), ICC_EOIR1_EL1 `S3_0_C12_C12_1`, ICC_BPR1_EL1 `S3_0_C12_C12_3` (bits 2:0), ICC_CTLR_EL1 `S3_0_C12_C12_4` (bit 0 CBPR, bit 1 EOImode: 0 = EOIR also deactivates, 10:8 PRIbits, 13:11 IDbits, 15 A3V, 18 RSS, 19 ExtRange), ICC_DIR_EL1 `S3_0_C12_C11_1`. At EL2, ICC_*_EL1 accesses trap unless ICC_SRE_EL2.SRE = 1. Group 1 Non-secure interrupts need IGROUPR bit = 1 (and IGRPMODR = 0); with DS = 1, IGROUPR = 1 is Group 1.

## Arm A-profile system registers (DDI 0601, 2026-09) and Base System Architecture 1.3

- **What:** the AArch64 register pages from "Arm A-profile Architecture Registers" (DDI 0601, release 2026-09) for CNTFRQ_EL0, CNTVCT_EL0, CNTV_CTL_EL0, CNTV_CVAL_EL0, CNTV_TVAL_EL0, CNTP_CTL_EL0, CNTKCTL_EL1, CNTHCTL_EL2, CPACR_EL1, FPCR, FPSR, HCR_EL2 and the ICC registers above; and the Arm Base System Architecture 1.3 (DEN0094F, 2026-12-07). The full Arm ARM (DDI 0487N.a) is a 132 MB PDF and was not downloaded: DDI 0601 is the register chapter of the same architecture release in per-register form.
- **Version:** DDI0601 2026-09; DEN0094F (BSA 1.3). Retrieved 2026-12-17.
- **Archived:** `research/local/arm-sysreg-ddi0601-2026-09/` (one HTML page per register), `research/local/arm-bsa-den0094f/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://developer.arm.com/documentation/ddi0601/2026-09/AArch64-Registers` (pages fetched as JSON from `https://documentation-service.arm.com/documentation/ddi0601/2026-09/<slug>`); `https://developer.arm.com/documentation/den0094/f` (PDF via `https://documentation-service.arm.com/static/6b17dbe23c59a124795fbce0`).

**Extract, for the arm64 generic timer and FP/SIMD state:**
- Encodings: CNTFRQ_EL0 `S3_3_C14_C0_0` (bits 31:0 counter Hz, set by firmware), CNTVCT_EL0 `S3_3_C14_C0_2`, CNTV_CTL_EL0 `S3_3_C14_C3_1`, CNTV_CVAL_EL0 `S3_3_C14_C3_2`, CNTV_TVAL_EL0 `S3_3_C14_C3_0`, CNTP_CTL_EL0 `S3_3_C14_C2_1`, CNTKCTL_EL1 `S3_0_C14_C1_0`, CPACR_EL1 `S3_0_C1_C0_2`, FPCR `S3_3_C4_C4_0`, FPSR `S3_3_C4_C4_1`.
- CNTV_CTL_EL0: bit 0 ENABLE, bit 1 IMASK, bit 2 ISTATUS (RO; valid only when enabled). The interrupt is asserted when ISTATUS = 1 and IMASK = 0; it stays asserted until CVAL moves past the count or the timer is masked or disabled. Fields reset UNKNOWN: write CTL before relying on it.
- CNTV_TVAL_EL0: write sets CVAL = CNTVCT + signed 32-bit value; read returns CVAL − CNTVCT (UNKNOWN if disabled). Condition met when CNTVCT − CVAL ≥ 0.
- **VHE:** when HCR_EL2.E2H (bit 34) is 1 and the kernel runs at EL2, `CNTV_CTL_EL0`/`CNTV_CVAL_EL0`/`CNTV_TVAL_EL0` access the EL2 virtual timer (CNTHV_*_EL2), CNTP_* access CNTHP_*_EL2, CNTVCT_EL0 reads the physical count without CNTVOFF, and CPACR_EL1 accesses CPTR_EL2. The EL2 virtual timer's interrupt is PPI 28 (and EL2 physical is 26), not 27/30. Limine may enter arm64 at EL2 with VHE (see `.learnings/limine-arm64-entry-state.md`), so the timer INTID depends on the entry EL.
- BSA PPI assignments (recommended, GICv2–v4): 30 EL1 non-secure physical timer (CNTP), 27 EL1 virtual timer (CNTV), 26 EL2 physical (CNTHP), 28 EL2 virtual (CNTHV, Armv8.1+), 29 secure physical (CNTPS), 20 secure EL2 physical, 19 secure EL2 virtual, 25 GIC maintenance, 23 PMU. Firmware tables may differ; software that assumes these values must still prefer the tables.
- CNTKCTL_EL1: bit 0 EL0PCTEN, bit 1 EL0VCTEN, bit 8 EL0VTEN, bit 9 EL0PTEN (EL0 access to counters and timers).
- CPACR_EL1.FPEN bits 21:20: 00 and 10 trap FP/SIMD at EL1 and EL0, 01 traps EL0 only, 11 traps nothing. ZEN bits 17:16 (SVE), SMEN bits 25:24 (SME) take precedence.
- FPCR: bits 0 FIZ, 1 AH, 2 NEP (FEAT_AFP), 8–12 IOE/DZE/OFE/UFE/IXE, 15 IDE, 19 FZ16, 22–23 RMode, 24 FZ, 25 DN, 26 AHP. FPSR: bits 0–4 IOC/DZC/OFC/UFC/IXC, 7 IDC, 27 QC. Both are 64-bit registers accessed by MRS/MSR.

## AAPCS64 (Arm Procedure Call Standard for AArch64), 2026Q3

- **What:** `aapcs64.rst` from Arm's `abi-aa` repository, CC-BY-SA-4.0 with a patent clause (`LICENSE` and `TRADEMARK_NOTICE` kept beside it).
- **Version:** release tag `2026Q3` (commit `a1b53459479e88f3492ca9b11a161313764ab138`). Retrieved 2026-12-17.
- **Archived:** `research/sources/arm-abi-aa-2026Q3/`
- **Origin:** `https://github.com/ARM-software/abi-aa/blob/2026Q3/aapcs64/aapcs64.rst`

**Extract, for the arm64 trap stubs (which V registers a call preserves):**
- v8–v15 are callee-saved, but only their low 64 bits (d8–d15); v0–v7 and v16–v31 are caller-saved. An interrupt or exception stub that calls managed code must therefore save all 32 Q registers (or at least v0–v7, v16–v31 and the high halves of v8–v15) plus FPCR and FPSR.
- FPSR (IDC, IXC, UFC, OFC, DZC, IOC, QC) is not preserved across calls. FPCR is global: exception-control bits 8–12, RMode 22–23, FZ 24, AH and FIZ (0–1) may be changed only by specific support functions; NEP (bit 2) must be 0 at public interfaces; other bits are reserved.

## Arm PrimeCell UART (PL011) TRM, r1p5

- **What:** the Programmers Model and interrupt sections of the ARM PrimeCell UART (PL011) Technical Reference Manual (DDI 0183G, r1p5), saved as one HTML file.
- **Version:** DDI0183G (r1p5). Retrieved 2026-12-17.
- **Archived:** `research/local/arm-pl011-ddi0183g/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://developer.arm.com/documentation/ddi0183/g` (topics `programmers-model/*` and `functional-overview/interrupts/*`, fetched from `https://documentation-service.arm.com/documentation/ddi0183/g/<slug>`).

**Extract, for the arm64 PL011 receive interrupt:**
- Offsets: `0x000` DR (bits 7:0 data; 8 FE, 9 PE, 10 BE, 11 OE on read), `0x004` RSR/ECR, `0x018` FR, `0x020` ILPR, `0x024` IBRD, `0x028` FBRD, `0x02C` LCR_H (bit 4 FEN enables the FIFOs), `0x030` CR (reset `0x0300`), `0x034` IFLS (reset `0x12`: RX and TX at half full), `0x038` IMSC, `0x03C` RIS, `0x040` MIS, `0x044` ICR (write-only), `0x048` DMACR.
- FR: bit 3 BUSY, 4 RXFE (RX empty), 5 TXFF, 6 RXFF, 7 TXFE; reset RXFE = TXFE = 1.
- IMSC/RIS/MIS/ICR share bit positions: 0 RIMIM, 1 CTSMIM, 2 DCDMIM, 3 DSRMIM, 4 RX (RXIM), 5 TX, 6 RT (receive timeout), 7 FE, 8 PE, 9 BE, 10 OE. In IMSC a 1 **enables** (unmasks) the interrupt; reset is all 0. Write 1 to ICR to clear.
- RX interrupt: with FIFOs on, asserted when the RX FIFO reaches the IFLS trigger level, cleared by reading below it or via ICR; with FIFOs off, asserted on each byte. RT interrupt: the RX FIFO is not empty and no data arrives for 32 bit periods; cleared by emptying the FIFO or writing ICR bit 6. Enable both RXIM and RTIM, or a short burst below the trigger level never interrupts.

## RISC-V PLIC specification 1.0.0

- **What:** `riscv-plic.adoc`, RISC-V Platform-Level Interrupt Controller Specification, CC-BY-4.0 (`LICENSE` kept beside it).
- **Version:** tag `1.0.0` (commit `f8ec1b7e9b1a92c34af8e0ab7eb33838813785a3`, 2023-03-12). Retrieved 2026-12-17.
- **Archived:** `research/sources/riscv-plic-1.0.0/`
- **Origin:** `https://github.com/riscv/riscv-plic-spec/blob/1.0.0/riscv-plic.adoc`

**Extract, for the riscv64 PLIC driver:**
- Map: priority of source n at `4·n` (source 0 does not exist; 1–1023); pending bits at `0x1000` (32 sources per word); enable bits for context c at `0x2000 + 0x80·c` (32 per word); threshold for context c at `0x200000 + 0x1000·c`, claim/complete at `0x200004 + 0x1000·c`. Up to 15872 contexts.
- Priority 0 means never interrupt; 1 is lowest; ties go to the lowest ID. The PLIC masks interrupts whose priority is ≤ the context's threshold (threshold 0 lets every non-zero priority through).
- Claim: read claim/complete; it returns the highest-priority pending ID for the context (0 = none) and clears its pending bit; it ignores the threshold. Complete: write the claimed ID back; the PLIC does not check it, and ignores an ID not enabled for the context. The gateway forwards no new request from that source until completion.
- A context is one privilege mode of one hart; notifications appear in `mip`/`sip` MEIP/SEIP. Context numbering is platform-defined: the DT `interrupts-extended` order gives it (see the Linux bindings and QEMU entries; on QEMU virt under TCG, context 2h is hart h M-mode and 2h + 1 is hart h S-mode).

## RISC-V Advanced Interrupt Architecture (AIA) 1.0

- **What:** the ratified AIA specification's LaTeX sources for the APLIC (`AdvPLIC.tex`), the IMSIC (`IMSIC.tex`) and the AIA CSRs (`CSRs.tex`), CC-BY-4.0 (`LICENSE` kept beside them).
- **Version:** tag `1.0` (commit `f24dd483d50e6a1448116dcf88b8b08e0863512c`, 2023-06-30). Retrieved 2026-12-17.
- **Archived:** `research/sources/riscv-aia-1.0/`
- **Origin:** `https://github.com/riscv/riscv-aia/tree/1.0/doc/src`

**Extract, for the riscv64 APLIC (direct and MSI mode) and IMSIC drivers:**
- **APLIC domain registers** (one control region per domain): `0x0000` domaincfg (bits 31:24 read-only `0x80`, bit 8 IE, bit 2 DM (0 direct, 1 MSI), bit 0 BE; reset IE = 0); `0x0004 + 4·(i−1)` sourcecfg[i], i = 1–1023 (bit 10 D = delegated to child, then bits 9:0 child index; else bits 2:0 SM: 0 inactive, 1 detached, 4 Edge1 rising, 5 Edge0 falling, 6 Level1 high, 7 Level0 low); `0x1BC0`/`0x1BC4` mmsiaddrcfg/h and `0x1BC8`/`0x1BCC` smsiaddrcfg/h (root machine domain only); `0x1C00` setip[0–31], `0x1CDC` setipnum, `0x1D00` in_clrip[], `0x1DDC` clripnum, `0x1E00` setie[], `0x1EDC` setienum, `0x1F00` clrie[], `0x1FDC` clrienum, `0x2000` setipnum_le, `0x2004` setipnum_be, `0x3000` genmsi, `0x3004 + 4·(i−1)` target[i]. An inactive source has read-only-zero pending, enable and target.
- **target[i]:** direct mode: bits 31:18 hart index, bits 7:0 IPRIO (1 … 2^IPRIOLEN − 1; writing 0 stores 1; smaller = higher priority, ties to the lower source). MSI mode: bits 31:18 hart index, 17:12 guest index (0 = supervisor file), 10:0 EIID (the identity the MSI sets in the IMSIC). Changing DM leaves every target UNSPECIFIED: rewrite them.
- **IDC (direct mode):** from offset `0x4000`, 32 bytes per hart index: `0x00` idelivery (1 = deliver), `0x04` iforce, `0x08` ithreshold (sources with priority number ≥ P are blocked; 0 = none blocked), `0x18` topi, `0x1C` claimi (bits 25:16 source, 7:0 priority; reading claimi clears that source's pending bit; 0 = spurious and clears iforce). Supervisor domain interrupts appear as `sip`.SEIP. In direct mode a level source's pending bit simply follows the wire.
- **MSI address** (machine domain): g = (hart index >> LHXW) & (2^HHXW − 1); h = hart index & (2^LHXW − 1); address = (Base PPN | g << (HHXS + 12) | h << LHXS) << 12. Supervisor domain: same with the smsiaddrcfg Base PPN and LHXS, the machine-level hart index, and `| guest index` inside the parentheses. Software may set these only in the root domain, so an S-mode kernel relies on what firmware locked in (or on the DT IMSIC description).
- **Level sources in MSI mode:** the APLIC clears pending when it sends the MSI and ignores the source until the wire drops. Before returning, the handler must either re-check the wire via in_clrip and loop, or write the source number to setipnum (which re-pends it only if still asserted). This matters for the NS16550A, which is level-triggered.
- **IMSIC:** one interrupt file per hart per privilege level, each a 4 KiB page: `0x000` seteipnum_le (write identity i to set pending bit i), `0x004` seteipnum_be. Identities 1 … N, N = 64k − 1, 63 ≤ N ≤ 2047; lower identity = higher priority. Files of hart h at A + h·2^C (C ≥ 12), with guest files contiguous after each supervisor file (S, G1, G2 …) and groups at g·2^E.
- **IMSIC CSRs (S-mode):** `siselect` `0x150`, `sireg` `0x151`, `stopei` `0x15C`, `stopi` `0xDB0`. siselect values: `0x70` eidelivery (0 off, 1 on, `0x40000000` = let a PLIC/APLIC deliver instead; reset to `0x40000000` if supported), `0x72` eithreshold (identities ≥ P blocked; 0 = none), `0x80`–`0xBF` eip0–63, `0xC0`–`0xFF` eie0–63. On RV64 only even-numbered eip/eie exist (each covers 64 identities); an odd number raises illegal instruction.
- **stopei:** bits 26:16 identity, 10:0 priority (same value). Any write claims (clears the pending bit of) the identity currently shown; so `csrrw rd, stopei, x0` reads and claims in one instruction, then `rd >> 16` is the identity. 0 = nothing pending.
- If Smstateen is implemented, `mstateen0` bits 60 (siselect/sireg), 59 (other AIA state) and 58 (IMSIC state, stopei) must be set by M-mode for S-mode access.

## Linux devicetree bindings (v7.3) and the Devicetree Specification v0.4

- **What:** Linux kernel DT binding schemas: `interrupt-controller/arm,gic.yaml`, `arm,gic-v3.yaml`, `sifive,plic-1.0.0.yaml`, `riscv,aplic.yaml`, `riscv,imsics.yaml`, `riscv,cpu-intc.yaml`, `timer/arm,arch_timer.yaml`, `riscv/cpus.yaml`, `riscv/extensions.yaml`, `serial/pl011.yaml`, `serial/arm,sbsa-uart.yaml` (file names flattened with `_`), each with its SPDX line (`GPL-2.0`, `GPL-2.0-only OR BSD-2-Clause`, or `GPL-2.0 OR MIT`; the three licence texts are kept). Also chapter 2 ("Devicetree Basics") of the Devicetree Specification v0.4, Apache-2.0 (`LICENSE`, `NOTICE`, `license.rst` kept). The generic interrupt binding is no longer a Linux file (it moved to the dt-schema project), so the specification's chapter is the source for `interrupts`, `interrupt-parent`, `interrupts-extended` and `#interrupt-cells`.
- **Version:** Linux tag `v7.3` (commit `c03c1a14507dfaf8b856c2608f9ac216021fc222`); devicetree-specification tag `v0.4`. Retrieved 2026-12-17.
- **Archived:** `research/sources/linux-v7.3-dt-bindings/`, `research/sources/devicetree-spec-v0.4/`. Modification: the committed YAML files have their `maintainers:` lists (names and e-mail addresses) removed; nothing else is changed. `serial/8250.yaml` carries a personal e-mail address in its copyright notice, which must not be edited, so it is kept whole in `research/local/linux-v7.3-dt-bindings/` (not committed: it contains personal data).
- **Origin:** `https://github.com/torvalds/linux/tree/v7.3/Documentation/devicetree/bindings`; `https://github.com/devicetree-org/devicetree-specification/blob/v0.4/source/chapter2-devicetree-basics.rst`.

**Extract, for the DT path on arm64 and riscv64:**
- Generic: `interrupt-parent` (phandle; default is the DT parent) and `interrupts` (specifiers whose size is the parent's `#interrupt-cells`); `interrupts-extended` = list of `<phandle specifier…>` and overrides `interrupts`; an `interrupt-controller` property marks a controller.
- GICv2: compatible `arm,cortex-a15-gic`, `arm,gic-400`, `arm,cortex-a7-gic`, … ; `reg` = distributor, CPU interface, then optional GICH and GICV. GICv3: compatible `arm,gic-v3`; `reg` = GICD, then one range per redistributor region (`#redistributor-regions`, default 1), then optional GICC, GICH, GICV; optional `redistributor-stride` (multiple of 64 KiB).
- GIC specifier: `#interrupt-cells` = 3 (4 for GICv3 with PPI partitions). Cell 1 type: 0 SPI, 1 PPI (GICv3 also 2 extended SPI, 3 extended PPI). Cell 2 number within the type: INTID = number + 32 for SPI, + 16 for PPI. Cell 3 flags bits 3:0: 1 rising edge, 2 falling edge (not for SPI), 4 level high, 8 level low (not for SPI); GICv2 bits 15:8 PPI CPU mask.
- Arch timer: compatible `arm,armv8-timer` (with `arm,armv7-timer`); `interrupts` in order: secure physical (if EL3), non-secure physical, virtual, EL2 physical, EL2 virtual (FEAT_VHE). Optional `interrupt-names` `sec-phys`, `phys`, `virt`, `hyp-phys`, `hyp-virt`. `clock-frequency` only for broken firmware; normally read CNTFRQ_EL0.
- PL011: compatible `arm,pl011`, `arm,primecell`; one `reg`, one `interrupts`. SBSA UART: `arm,sbsa-uart`.
- NS16550A (from the local `8250.yaml`): compatible `ns16550a` (others include `ns16550`, `ns16750`); `reg` 1 item; `interrupts` 1 item; `clock-frequency` or `clocks` required; `reg-shift` (register offsets are shifted left by it), `reg-io-width` (access size in bytes), `reg-offset`.
- RISC-V hart interrupt controller: each `cpu` node has child `interrupt-controller` with compatible `riscv,cpu-intc`, `#interrupt-cells` = 1; cells 1 = S software, 5 = S timer, 9 = S external (QEMU also uses 11 = M external). `timebase-frequency` (the `time` CSR rate) lives in `/cpus`, not in each `cpu`. `riscv,isa-extensions` strings include `"sstc"`, `"ssaia"` and `"smaia"`.
- PLIC: compatible `sifive,plic-1.0.0` (QEMU: `"sifive,plic-1.0.0", "riscv,plic0"`, deprecated, QEMU only); `#address-cells` 0; `riscv,ndev` = number of sources (valid 1 … ndev). `interrupts-extended` lists the contexts in context order: entry k is context k; `-1` marks an absent context. The cell after each cpu-intc phandle (9 or 11) says whether the context is S- or M-mode, which is how a kernel finds its own S-mode context.
- APLIC: compatible `qemu,aplic` or vendor, plus `riscv,aplic`; `#interrupt-cells` = 2 (QEMU writes `<source 4>`: source number then flags); `riscv,num-sources` (1–1023). A direct-mode domain has `interrupts-extended` = harts (IDC i ↔ entry i, or `riscv,hart-indexes`); an MSI-mode domain has `msi-parent` pointing at an IMSIC node; both present = either mode. `riscv,children` and `riscv,delegation` (child phandle, first, last source) describe delegation done by firmware.
- IMSIC: compatible `qemu,imsics` or vendor, plus `riscv,imsics`; `#interrupt-cells` = 0; `msi-controller`; `#msi-cells` = 0; `reg` = one range per group; `interrupts-extended` = the harts (cell 9 for the S-level node, 11 for M); `riscv,num-ids`; `riscv,guest-index-bits` (0–7, default 0), `riscv,hart-index-bits` (0–15, default from the hart count), `riscv,group-index-bits` (0–7), `riscv,group-index-shift`. MSI target address = group index | hart index | guest index | 12 zero bits.

## QEMU v10.2.1 machine sources

- **What:** QEMU source files that fix the test machines' facts, GPL-2.0 (`COPYING` kept): `hw/arm/virt.c`, `include/hw/arm/virt.h`, `include/hw/arm/bsa.h`, `hw/riscv/virt.c`, `include/hw/riscv/virt.h`, `include/hw/intc/riscv_aplic.h`, `include/hw/intc/riscv_imsic.h`, `hw/i386/pc.c`, `include/hw/i386/pc.h`, `include/hw/southbridge/ich9.h`, `hw/acpi/core.c`, `include/hw/acpi/acpi.h`, `hw/char/serial.c` (path `/` flattened to `_`).
- **Version:** tag `v10.2.1` (commit `2d3df8abca265c9bcc9e438d691d561592060998`). Retrieved 2026-12-17.
- **Archived:** `research/sources/qemu-v10.2.1/`. Six further files carry personal e-mail addresses in their copyright notices, so they are kept whole in `research/local/qemu-v10.2.1/` (not committed: they contain personal data): `hw/i386/pc_q35.c`, `hw/i386/acpi-build.c`, `hw/acpi/aml-build.c`, `hw/arm/virt-acpi-build.c`, `include/hw/timer/hpet.h`, `include/hw/intc/riscv_aclint.h`.
- **Origin:** `https://github.com/qemu/qemu/tree/v10.2.1` (mirror of `https://gitlab.com/qemu-project/qemu`).

**Extract, for the M4 tests on QEMU:**
- **arm `virt`:** GICD `0x08000000` (64 KiB), GICv2 GICC `0x08010000`, GICv2m `0x08020000`, ITS `0x08080000`, GICv3 redistributors `0x080A0000` (size `0xF60000`); UART0 (PL011, `arm,pl011`) `0x09000000`, size 4 KiB, SPI 1 = **INTID 33**, level high. Timer PPIs (`bsa.h`): 30 EL1 physical, 27 EL1 virtual, 26 EL2 physical, 28 EL2 virtual (present only when the CPU has it), 29 secure; DT cells are INTID − 16, flags level high (`GIC_FDT_IRQ_FLAGS_LEVEL_HI`), plus a CPU mask on GICv2. `gic-version` unset (`NOSEL`) gives GICv2 if the accelerator supports it and there are at most 8 CPUs, else GICv3; `max` picks v4 > v3 > v2. The ACPI GTDT (revision 3) uses the INTIDs directly with flags 0 (level, active high) and always-on set on the EL1 physical timer; the SPCR is revision 2, PL011 type 3, GIC bit, GSI 33.
- **riscv `virt`:** PLIC at `0x0C000000` (priority `0x0`, pending `0x1000`, enable `0x2000` + `0x80`·ctx, context `0x200000` + `0x1000`·ctx); APLIC M-level `0x0C000000`, S-level `0x0D000000` (size `0x4000 + 32·harts` rounded to 16 KiB); IMSIC M files `0x24000000`, S files `0x28000000`, one 4 KiB page per hart (times 2^guest-bits with `aia-guests`), group stride 16 MiB; UART0 (ns16550a, `reg` size `0x100`, `clock-frequency` 3686400, no `reg-shift` property, so byte-spaced registers) `0x10000000`, **IRQ 10** (`UART0_IRQ`); VirtIO IRQs 1–8, RTC 11, PCIe 32–35. 96 sources, 3 priority bits, 255 MSI identities. `aia=` accepts `none` (PLIC, default), `aplic` (APLIC direct mode) and `aplic-imsic` (APLIC in MSI mode plus IMSICs); `aia-guests` sets guest files. Under TCG the PLIC's `interrupts-extended` lists (hart, 11) then (hart, 9) for each hart, so context 2h is M-mode and 2h + 1 is S-mode; under KVM only S-mode contexts. In `aplic`/`aplic-imsic` mode the UART's `interrupts` is `<10 4>` with 2 cells. `timebase-frequency` is 10 MHz (`RISCV_ACLINT_DEFAULT_TIMEBASE_FREQ`, in the local `riscv_aclint.h`) under TCG.
- **x86 `q35`/`pc`:** `hpet` machine property defaults to on when built with HPET (`pcms->hpet_enabled = true`); `hpet=off` removes it. HPET at `0xFED00000` (1 KiB), 10 ns period (100 MHz), 3 timers minimum; on q35 the HPET's interrupt capability mask is `0xff0104` (IRQ 2, 8, 16–23). PM timer: 3.579545 MHz, 24-bit (`acpi_pm_tmr_get` masks `0xffffff`); the FADT (revision 3) gives `PM_TMR_BLK` = PM I/O base + 8, `PM_TMR_LEN` 4 and does not set TMR_VAL_EXT. The emulated 16550 raises its IRQ from IIR alone (no OUT2 gate).
