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
- **Archived:** `research/sources/dotnet-runtime-v11.0.1/` (`jit-CMakeLists.txt`, `runtime.proj`, `LICENSE.TXT`)
- **Origin:** `https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/jit/CMakeLists.txt` and `https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/runtime.proj`.

**Extract, for building the riscv64 JIT (`build/lib/clrjit.sh`, `docs/toolchain.md` "riscv64 JIT"):**
- On an x64 or arm64 host, `jit/CMakeLists.txt` builds the cross-JITs `clrjit_universal_arm64_<host>`, `clrjit_unix_x64_<host>`, `clrjit_win_x64_<host>` and others. `clrjit_unix_loongarch64_<host>` and `clrjit_unix_riscv64_<host>` are built only when `CLR_CMAKE_BUILD_COMMUNITY_ALTJITS` is 1. Microsoft's ILCompiler package ships the former set, not the community ones.
- `runtime.proj` maps the `clr.alljitscommunity` subset to `build-runtime.sh -component alljits -cmakeargs "-DCLR_CMAKE_BUILD_COMMUNITY_ALTJITS=1"`.
- Each cross-JIT is installed into the `alljits` component; with `CLR_CROSS_COMPONENTS_BUILD` the host JIT is not copied into `sharedFramework`, which is all that flag changes in the JIT's own build rules.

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
