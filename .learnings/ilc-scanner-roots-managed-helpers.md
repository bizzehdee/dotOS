# ILC requires twelve managed helpers in any system module, used or not

Established: 2026-12-16

ILCompiler 11.0.0's IL scanner roots twelve helpers in every compilation, even a kernel
that never copies a struct or casts: `System.Buffer.BulkMoveWithWriteBarrier`,
`System.SpanHelpers.{Memmove, Fill, ClearWithoutReferences}`, and eight
`System.Runtime.TypeCast` methods. A custom system module that lacks one stops ILC with
`Expected type 'System.Buffer' not found in module 'DotKernel.Corlib'` (then
`System.Runtime.TypeCast`, and so on).

**Evidence:** the failures above came from a scratch kernel on 2026-12-16. The cause is
`ILScanner.Scan()` in `https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/ILScanner.cs`, which adds
them as roots "not tracked by scanner".

**Apply:** `DotKernel.Corlib` must keep all twelve. The `SpanHelpers` ones must be real
implementations, because the JIT calls them for struct copies and zeroing. The casting ones
forward to the kernel's `Core/Rt/CastHelpers.cs` (M3 #17). After an ILCompiler upgrade, check `ILScanner.Scan()` for changes to
this list.
