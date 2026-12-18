# Roslyn's targets replace GlobalAnalyzerConfigFiles items

Established: 2026-12-18

Adding `<GlobalAnalyzerConfigFiles Include="…" />` in `src/Directory.Build.targets` had no effect: the SDK's
`Microsoft.Managed.Core.targets` defines that item set itself, and `-getItem:GlobalAnalyzerConfigFiles` showed only its
own generated `.globalconfig`. Passing the same file as an `EditorConfigFiles` item works: a file with
`is_global = true` is honoured as a global config wherever it comes from.

**Evidence:** `dotnet msbuild src/Corlib.Safe/DotKernel.Corlib.Safe.csproj -getItem:…` on 2026-12-18; the kernel
analyzers kept firing on the corlib until the item name changed.

**Apply:** switch analyzer rules per project with a global config passed as `EditorConfigFiles` (#45's
`src/Analyzers/*.globalconfig`).
