# Research index

Archived external sources the project relies on. Each entry says what the source is, which version, where the copy lives, where it came from, and what was taken from it.

## ILCompiler (NativeAOT) 11.0.0 source

- **What:** ILCompiler source files from `dotnet/runtime`, MIT licence (the notice is kept in each file).
- **Version:** tag `v11.0.0`, which matches the pinned ILCompiler package 11.0.0. Retrieved 2026-12-16.
- **Archived:** `research/sources/dotnet-runtime-v11.0.0/`
- **Origin:** `https://github.com/dotnet/runtime/tree/v11.0.0/src/coreclr/tools`. Files: `aot/ILCompiler.Compiler/Compiler/JitHelper.cs`, `aot/ILCompiler.Compiler/Compiler/ILScanner.cs`, `Common/TypeSystem/IL/Stubs/UnsafeIntrinsics.cs`, `Common/TypeSystem/IL/NativeAotILProvider.cs`, `Common/Compiler/MethodExtensions.cs`.

**Extract, for writing `DotKernel.Corlib` and the kernel runtime helpers:**
- `ILScanner.Scan()` roots 12 helpers in every compilation, whether the code uses them or not: `System.Buffer.BulkMoveWithWriteBarrier`; `System.SpanHelpers.Memmove`, `Fill` and `ClearWithoutReferences`; and `System.Runtime.TypeCast` `CheckCastAny`, `CheckCastInterface`, `CheckCastClass`, `CheckCastClassSpecial`, `IsInstanceOfAny`, `IsInstanceOfInterface`, `IsInstanceOfClass` and `IsInstanceOfException`. A custom system module must define them all, or ILC stops with `Expected type '…' not found in module`.
- `JitHelper.GetEntryPoint()` maps each JIT helper either to a **native symbol** that the image must define (for example `RhpThrowEx`, `RhpNewFast`, `RhpAssignRef`, or on arm64 `RhpAssignRefArm64`, `RhpReversePInvoke`, `RhpFallbackFailFast`, `memset`, `fmod`), or to a **managed method** that ILC looks up by namespace, type and name in the system module (`ThrowHelpers.Throw*`, `RuntimeExports.RhBox`, `TypeCast.StelemRef`, `Math.DivInt64`, and others).
- `NativeAotILProvider` replaces the body of any `[Intrinsic]` method on a type named `System.Runtime.CompilerServices.Unsafe` with IL from `UnsafeIntrinsics`. It matches by type and method name, so a custom system module gets the real `Unsafe` code generation. Supported names include `As`, `AsRef`, `AsPointer`, `Add`, `AddByteOffset`, `AreSame`, `IsAddressLessThan`, `NullRef`, `IsNullRef`, `SizeOf`, `Read` and `Write`.
- `MethodExtensions` reads `System.Runtime.RuntimeImportAttribute` (symbol name = the last positional argument) and `System.Runtime.RuntimeExportAttribute` (the first positional argument, or the `EntryPoint` named argument). Both attributes must live in namespace `System.Runtime`.
