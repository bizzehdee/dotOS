# Roslyn reports attribute applications as object creations

Established: 2026-12-16

With Microsoft.CodeAnalysis 5.12.0, an attribute such as `[RuntimeExport("RhpNewFast")]` or
`[StructLayout(...)]` reaches an analyzer as an `IObjectCreationOperation` of the attribute's class,
under an `IAttributeOperation`. A rule that flags `new` of a class flags every attribute in the
code, although nothing is created at run time: attributes are metadata.

**Evidence:** the first build of the kernel with DK0001 on 2026-12-16 reported 92 errors on x64, all
on attributes (`UnmanagedCallersOnly`, `RuntimeExport`, `StructLayout`, `AttributeUsage`,
`KernelAllocates`). Skipping operations under an `IAttributeOperation` left none.

**Apply:** an analyzer rule about run-time behaviour must skip `IAttributeOperation` subtrees
(`KernelAllocationAnalyzer.InAttribute`). `AttributesAreNotAllocations` in `tests/Analyzers` guards it.
