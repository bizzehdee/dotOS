# A `volatile` field needs IsVolatile in the corlib

Established: 2026-12-17

C# marks a `volatile` field with the `System.Runtime.CompilerServices.IsVolatile` modifier. With a custom
corlib that lacks the type, the compiler rejects every `volatile` field with CS0518 ("Predefined type
'System.Runtime.CompilerServices.IsVolatile' is not defined or imported"). `DotKernel.Corlib` declares it
as an empty static class. C# also refuses `volatile long` and `volatile ulong`; the corlib's 64-bit
`Volatile.Read`/`Write` go through `volatile nint`/`nuint` fields, as CoreLib's do on 64-bit targets.

A related trap for code compiled both for the kernel and the host tests: CoreLib's
`Interlocked.ExchangeAdd` is internal, so dual-compiled code must use `Interlocked.Add` (which returns
the new value), and the kernel corlib keeps the same shape.

**Evidence:** the first probe build of `System.Threading.Volatile` on 2026-12-17 failed with CS0518; the
host test project failed with CS0117 on `Interlocked.ExchangeAdd`.

**Apply:** read before adding a corlib type that C# itself refers to, or a `System.Threading` member that
dual-compiled code will call.
