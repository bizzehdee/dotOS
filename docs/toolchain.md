# Toolchain

How DotKernel images are built: the tools and versions pinned, and the exact flags that work. [Plan §4](PLAN.md#4-toolchain-and-build-pipeline) states the intent; this document records what M0 confirmed. No step depends on a particular build host. Each tool below is looked up on `PATH`, or through the SDK, at build time.

## Versions and pins

| Tool | Version | Pinned in | Notes |
|---|---|---|---|
| .NET SDK | 11.0.100 (`rollForward: latestPatch`) | `global.json` | Provides `dotnet build` and the C# compiler. |
| ILCompiler (`ilc`) | 11.0.0 exactly | `build/ilcompiler/IlCompiler.Restore.csproj` (`IlcVersion`) | The version SDK 11.0.100 bundles for net11.0. The package is `runtime.<host RID>.Microsoft.DotNet.ILCompiler`; the host RID comes from the SDK (`NETCoreSdkPortableRuntimeIdentifier`), and one host package targets every architecture. |
| xUnit v3 | 4.0.4 | `tests/Directory.Packages.props`, `tests/Integration/packages.lock.json` | Test-only. Runs on Microsoft Testing Platform, selected in `global.json`. |

## Commands

| Command | Does |
|---|---|
| `build/build.sh --arch x64\|arm64\|all` | Compiles the C# to IL, then the IL to `out/<arch>/obj/kernel.o`. Also compiles the runtime helper probe to `out/<arch>/probe/probe.o` (see [Runtime helpers](#runtime-helpers)). |
| `build/test.sh` | `build.sh --arch all`, then `dotnet test` on `tests/Integration`. Extra arguments go to `dotnet test`. |

## C# to IL

Every project compiled into an image imports `src/Directory.Build.props`: no BCL (`NoStdLib`, `NoConfig`, `DisableImplicitFrameworkReferences`), `RuntimeMetadataVersion=v4.0.30319`, `AllowUnsafeBlocks`, `LangVersion=preview`, `UseRuntimeAsync=false`, deterministic builds, and warnings as errors. `DotKernel.Corlib` is the only referenced assembly.

`src/Kernel/DotKernel.Kernel.csproj` takes `-p:KernelArch=x64|arm64`. It compiles `Core/**`, `Hal/Common/**` and `Hal/X64/**` or `Hal/Arm64/**`, and writes to `bin/<arch>/` and `obj/<arch>/`, so builds for different architectures never share output. Any other value stops the build.

C# 15's `updated-memory-safety-rules` feature is not set: SDK 11.0.100 accepts the flag but does not enforce it (`.learnings/updated-memory-safety-rules-not-enforced.md`).

## IL to ELF: ILC flags

`build/lib/ilc.sh` writes the flags to a response file beside each object (`out/<arch>/obj/kernel.ilc.rsp`), so every build records exactly what it ran.

| Flag | Why |
|---|---|
| `--systemmodule:DotKernel.Corlib`, `-r:<DotKernel.Corlib.dll>` | Our corlib replaces `System.Private.CoreLib` (plan D3). |
| `--targetos:linux` | The only OS target whose object format, ELF, exists for all three architectures (plan D2). We link the objects ourselves, so no Linux library is involved. |
| `--targetarch:x64` / `arm64` | One object per architecture, from the same IL. One host `ilc` emits both. |
| `--instruction-set:x86-64-v2,-optimistic` / `armv8-a,-optimistic` | The .NET 11 baselines (plan §4, §17). `-optimistic` turns off code that checks CPU features at run time through a variable the .NET runtime fills in at startup, which the kernel has no reason to provide. |
| `-O` | Optimised code. It also turns on the IL scanner and compile-time static preinitialisation, which the kernel relies on (plan M3). |
| `-g` | DWARF debug information, for source-level GDB (plan §16). |
| `--nativelib` | Library mode: no `main`, no runtime startup code. `[UnmanagedCallersOnly(EntryPoint = …)]` methods become global symbols; the kernel's is `kmain`. |
| `--stacktracedata:none`, `--reflectiondata:none` | No stack-trace or reflection metadata; the kernel uses neither. |

## Runtime helpers

ILC demands two kinds of helper from the code it compiles:

- **Native symbols.** ILC leaves these undefined in the object, and the link must resolve them. The kernel provides them in `Kernel/Core/Rt` (plan §5); the M3 runtime helpers task (#17) implements them.
- **Managed helpers.** ILC finds these by namespace, type and name in the system module, `DotKernel.Corlib`. If one is missing, ILC stops with `Expected type|method|field '…' not found`.

`tests/RuntimeHelperProbe` records both. It has one `[UnmanagedCallersOnly]` export per language feature, is compiled with the kernel's ILC flags, and is never linked. Its factories are `NoInlining`, and its interface has five unrelated implementers, so that ILC cannot devirtualise the calls being probed. `build/ilc-native-symbols/x64.txt` and `arm64.txt` list each probe object's undefined symbols. `RequiredSymbolsTests` fails, naming each extra or missing symbol, when an ILC change alters either list.

### Native symbols

| Symbol | x64 | arm64 | Demanded by |
|---|---|---|---|
| `RhpReversePInvoke`, `RhpReversePInvokeReturn` | yes | yes | Every `[UnmanagedCallersOnly]` method, on entry and exit, and the module initialiser ILC generates. The minimal kernel needs only these two. |
| `RhpNewFast` | yes | yes | Allocating an object: `new` of a class, boxing, creating a delegate, creating an exception. |
| `RhpNewArrayFast` | yes | yes | Allocating an array of non-reference elements. |
| `RhpNewPtrArrayFast` | yes | yes | Allocating an array of references. |
| `RhpAssignRef` | yes | | GC write barrier: storing a reference into the heap or into a static (a generic static of reference type, a delegate's fields). |
| `RhpAssignRefArm64` | | yes | The same write barrier, under its arm64 name and calling convention. |
| `RhpInterfaceDispatch` | yes | yes | An interface call that ILC could not devirtualise. See [Interface dispatch](#interface-dispatch). |
| `RhpDispatchResolve` | yes | yes | A call to a generic virtual method. |
| `RhpThrowEx` | yes | yes | `throw`. |
| `RhpFallbackFailFast` | yes | yes | `FailFast.Now()` in our corlib (`[RuntimeImport]`), and the fail-fast after a stack-buffer cookie mismatch (`stackalloc`). |
| `__security_cookie` | yes | yes | `stackalloc`: the stack-buffer overrun cookie. The kernel must define it, and should set it to a random value early in boot. |
| `__tls_get_addr` | yes | | `[ThreadStatic]`, through the general-dynamic TLS model. arm64 uses TLS descriptor relocations against `tls_InlinedThreadStatics` instead, with no named import. The kernel bans `[ThreadStatic]` (plan M3); this matters to the user runtime. |
| `fmod`, `fmodf` | yes | yes | `%` on `double` and on `float`. |

These features need no native symbol on either architecture: virtual calls, casts, unboxing, large struct copy and zeroing, static constructors, generic statics of value type, 64-bit multiply, divide and remainder, float-to-integer conversions, checked arithmetic, and `string` allocation. Their code is inline, or it calls a managed helper.

### Managed helpers

Always rooted: ILC's IL scanner requires these in every image, whether or not the code uses them (`.learnings/ilc-scanner-roots-managed-helpers.md`).

| Type | Methods |
|---|---|
| `System.Buffer` | `BulkMoveWithWriteBarrier` |
| `System.SpanHelpers` | `Memmove`, `Fill(ref byte, byte, nuint)`, `ClearWithoutReferences` |
| `System.Runtime.TypeCast` | `CheckCastAny`, `CheckCastInterface`, `CheckCastClass`, `CheckCastClassSpecial`, `IsInstanceOfAny`, `IsInstanceOfInterface`, `IsInstanceOfClass`, `IsInstanceOfException` |

Required by a feature: ILC stops if the probe uses the feature and the member is missing. All are fail-fast stubs until M3.

| Feature | Type | Members |
|---|---|---|
| Arrays | `System.Array<T>` | The type: the base of every `T[]`. |
| Covariant array store | `System.Runtime.TypeCast` | `StelemRef` (probe). `LdelemaRef`, for `ref` to an element of a reference array, is mapped in `JitHelper.cs` and stubbed too. |
| Boxing and unboxing | `System.Runtime.RuntimeExports` | `RhUnbox2` (probe; ILC boxes inline with `RhpNewFast`). `RhBox`, `RhUnboxNullable` and `RhUnboxTypeTest` are mapped in `JitHelper.cs` and stubbed too. |
| Casts, delegates | `System.Type`, `System.RuntimeType` | The types. |
| Delegates | `System.Delegate` | The runtime's fields, with its names and order: `_helperObject`, `_target`, `_methodPtr`, `_extraFunctionPointerOrData`. ILC's generated constructors and `Invoke` stubs read them by name. `InitializeOpenStaticThunk` (static method) and `InitializeClosedInstance` (instance method) come from the probe. `InitializeClosedStaticThunk` and `InitializeClosedInstanceSlow` are stubbed too. Delegates to generic virtual or interface methods need `InitializeClosedInstanceWithGVMResolution` and `InitializeClosedInstanceToInterface`, which are not stubbed yet (`DelegateCreationInfo.cs`). |
| Checked float-to-integer conversion | `System.Math` | `ConvertToInt32Checked`, `ConvertToUInt32Checked`, `ConvertToInt64Checked`, `ConvertToUInt64Checked` |
| Checked arithmetic | `Internal.Runtime.CompilerHelpers.ThrowHelpers` | `ThrowOverflowException` |
| 64-bit divide (arm64 only: x64 relies on the CPU's divide fault) | `Internal.Runtime.CompilerHelpers.ThrowHelpers` | `ThrowDivideByZeroException` |
| A static constructor ILC cannot run at compile time | `System.Runtime.CompilerServices.ClassConstructorRunner` | `CheckStaticClassConstructionReturnGCStaticBase`, `…NonGCStaticBase`, `…ThreadStaticBase` |
| `[ThreadStatic]` | `Internal.Runtime.ThreadStatics` | `GetThreadStaticBaseForType`, `GetInlinedThreadStaticBaseSlow` |
| `new string(…)` | `System.String` | A static `Ctor` with the same parameters as the constructor. ILC calls it in place of the constructor. |

When ILC cannot compile a method because a type, member or assembly is missing, it gives the method a body that calls one of nine `ThrowHelpers` methods: `ThrowTypeLoadException`, `ThrowTypeLoadExceptionWithArgument`, `ThrowMissingMethodException`, `ThrowMissingFieldException`, `ThrowFileNotFoundException`, `ThrowInvalidProgramException`, `ThrowInvalidProgramExceptionWithArgument`, `ThrowBadImageFormatException` and `ThrowMarshalDirectiveException`. It then still fails the build, with `error IL1005` naming the missing type. Our corlib defines all nine. Without them the build also fails, but the error names only the missing helper and hides the cause (`.learnings/ilc-throw-helpers-name-load-failures.md`).

### Interface dispatch

.NET 11 changed how interface calls reach the runtime.

- **ILC 7** (MOOS pins `7.0.0-alpha.1.22074.1`): each call site calls indirectly through its dispatch cell. ILC fills each cell with a pointer to `RhpInitialDynamicInterfaceDispatch`, and the runtime rewrites the cell after the first call (`research/sources/dotnet-runtime-v7.0.0/InterfaceDispatchCellNode.cs`).
- **ILC 11**: each call site loads the address of its cell into register 11 (`r11` on x64, `x11` on arm64, observed in the probe objects) and calls `RhpInterfaceDispatch` directly. The cells are zero-filled `.bss`. The stub must find the target method from the cell and the object's `MethodTable`, and may cache the result in the cell (`CorInfoImpl.RyuJit.cs`, archived under `research/sources/dotnet-runtime-v11.0.0/`).

MOOS exports no interface-dispatch symbol at all, so its kernel cannot use interface calls that ILC does not devirtualise; it is no model for this helper. MOOS does show the pattern for the simpler helpers: each one is a C# `[RuntimeExport]` method (`research/sources/moos-6dc9964/`). zerosharp is not archived or used as a source, because its repository has no licence.

### Refreshing the lists after an ILC version bump

1. Change `IlcVersion` in `build/ilcompiler/IlCompiler.Restore.csproj`, and the SDK pin in `global.json` if it changes too.
2. Run `build/build.sh --arch all`. For each `Expected type|method|field '…' not found` error, add a fail-fast stub to `DotKernel.Corlib` under the namespace and type named. Check the new member's signature against the `dotnet/runtime` source at the new tag, and archive that source under `research/`.
3. Run `build/test.sh`. If `RequiredSymbolsTests` fails, its message names each symbol ILC now demands and each it no longer demands. Edit `build/ilc-native-symbols/<arch>.txt` to match. Keep the file sorted in byte order, one symbol per line.
4. Update the tables in this section, and the M3 helpers task, for each symbol added or removed.

## Why `PublishAot` is not used

Plan §4 first sketched the kernel as an SDK project with `PublishAot=true` and `IlcSystemModule`. That fails. Once `DisableImplicitFrameworkReferences=true` (needed so that nothing references the real BCL), the SDK no longer resolves the ILCompiler pack, and `ImportRuntimeIlcPackageTarget` stops with `The ResolvedILCompilerPack ItemGroup is required`. Calling `ilc` directly is the plan's documented fallback. It also makes every flag explicit (`.learnings/publishaot-cannot-use-custom-corlib.md`).

## Open questions

None.

## Revision history

| Date | Change | Summary |
|---|---|---|
| 2026-12-16 | Created | Pinned versions, the C#-to-IL settings, the ILC flags and why `PublishAot` is not used. |
| 2026-12-16 | Runtime helpers | The native symbols and managed helpers ILC 11 demands per architecture, the interface-dispatch change since ILC 7, and how to refresh the checked-in lists. |
