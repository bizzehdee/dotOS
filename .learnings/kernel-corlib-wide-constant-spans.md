# Constant spans wider than a byte do not compile against the kernel corlib

Established: 2026-12-17

A collection expression of constants typed `ReadOnlySpan<uint>` (or any element wider than a byte) needs
`System.Runtime.CompilerServices.RuntimeHelpers.CreateSpan<T>`, which `DotKernel.Corlib` does not have.
Without it Roslyn (SDK 11.0.101) falls back to caching an array built from the blob, and crashed with a
stack trace through `TryEmitOptimizedReadonlySpanCreation` instead of reporting an error. A
`ReadOnlySpan<byte>` of constants is emitted as plain data, but analyzer DK0001 reports every collection
expression as an allocation, so it is refused too. A `static readonly` array would need a static
constructor unless ILC preinitialises it.

**Evidence:** building `Core/Sched/Weights.cs` on 2026-12-17: the `uint` span crashed the compiler; the byte
span was reported as DK0001.

**Apply:** for a small constant table in kernel code, use a `switch` expression (`Weights.ForNice`); read
before adding `CreateSpan` to the corlib or exempting constant byte spans from DK0001.
