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
| `build/build.sh --arch x64\|arm64\|all` | Compiles the C# to IL, then the IL to `out/<arch>/obj/kernel.o`. |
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

## Why `PublishAot` is not used

Plan §4 first sketched the kernel as an SDK project with `PublishAot=true` and `IlcSystemModule`. That fails. Once `DisableImplicitFrameworkReferences=true` (needed so that nothing references the real BCL), the SDK no longer resolves the ILCompiler pack, and `ImportRuntimeIlcPackageTarget` stops with `The ResolvedILCompilerPack ItemGroup is required`. Calling `ilc` directly is the plan's documented fallback. It also makes every flag explicit (`.learnings/publishaot-cannot-use-custom-corlib.md`).

## Open questions

None.

## Revision history

| Date | Change | Summary |
|---|---|---|
| 2026-12-16 | Created | Pinned versions, the C#-to-IL settings, the ILC flags and why `PublishAot` is not used. |
