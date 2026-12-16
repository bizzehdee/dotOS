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
  - SBI v3.0: `ext-base.adoc`, `ext-debug-console.adoc`, `binary-encoding.adoc` (CC-BY-4.0);
  - the privileged architecture's supervisor chapter, `supervisor.adoc` (CC-BY-4.0);
  - the semihosting binary interface, `binary-interface.adoc` (CC-BY-SA-4.0).
- **Version:** `riscv-non-isa/riscv-sbi-doc` tag `v3.0` (commit `c33ad9f4`); `riscv/riscv-isa-manual` release `riscv-isa-release-25d24b1-2026-12-15` (commit `25d24b1f`); `riscv-non-isa/riscv-semihosting` tag `1.0` (commit `fea5e3d3`). Retrieved 2026-12-16.
- **Archived:** `research/sources/riscv-sbi-v3.0/`, `research/sources/riscv-privileged-25d24b1/`, `research/sources/riscv-semihosting-1.0/`
- **Origin:** `https://github.com/riscv-non-isa/riscv-sbi-doc/tree/v3.0/src`, `https://github.com/riscv/riscv-isa-manual/blob/riscv-isa-release-25d24b1-2026-12-15/modules/priv/pages/supervisor.adoc`, `https://github.com/riscv-non-isa/riscv-semihosting/blob/1.0/src/binary-interface.adoc`.

**Extract, for the riscv64 HAL (`src/Kernel/Hal/RiscV64/`):**
- An SBI call puts the extension ID in `a7`, the function ID in `a6` and arguments in `a0`–`a5`, then `ecall`; it returns `sbiret { error in a0, value in a1 }`, and the callee preserves every other register.
- Base extension, EID `0x10`: FID 3 `sbi_probe_extension(eid)` returns 0 if absent; FIDs 4, 5 and 6 return `mvendorid`, `marchid` and `mimpid`, for which 0 is always legal.
- Debug Console extension, EID `0x4442434E` ("DBCN"): FID 2 `sbi_debug_console_write_byte(byte)` writes one byte, with no address to translate. It replaces the legacy console putchar, EID `0x01`.
- `sstatus` (SXLEN 64): SIE bit 1, SPIE 5, SPP 8, VS bits 9–10, FS bits 13–14, SUM bit 18, MXR bit 19. With SUM = 0, an S-mode access to a page U-mode can access faults.
- `scause`: top bit = interrupt. Exceptions: 0 instruction misaligned, 1 instruction access fault, 2 illegal instruction, 3 breakpoint, 4 load misaligned, 5 load access fault, 6 store/AMO misaligned, 7 store/AMO access fault, 8 and 9 environment call from U- and S-mode, 12 instruction page fault, 13 load page fault, 15 store/AMO page fault, 18 software check, 19 hardware error. Interrupts: 1 supervisor software, 5 supervisor timer, 9 supervisor external, 13 counter overflow.
- `satp`.MODE (bits 63–60): 8 = Sv39, 9 = Sv48, 10 = Sv57; PPN in bits 43–0. A PTE has V, R, W, X, U, G, A, D in bits 0–7 and the PPN from bit 10; R or X set makes a leaf; W without R is reserved; a superpage's PPN must be aligned to its size. The page-fault causes do not say whether the page was missing or the access forbidden.
- Semihosting: `slli x0, x0, 0x1f; ebreak; srai x0, x0, 7`, all 32-bit, with the operation in `a0` and its argument in `a1`; the sequence and its data must be mapped.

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
