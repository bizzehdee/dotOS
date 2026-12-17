# Keep ILC's type-load throw helpers in DotKernel.Corlib: without them, errors hide their cause

Established: 2026-12-16

When ILC cannot compile a method, because a type, member or assembly it refers to is missing,
it gives the method a body that calls a helper in
`Internal.Runtime.CompilerHelpers.ThrowHelpers` (`ThrowTypeLoadException`,
`ThrowMissingMethodException`, and so on). With `-O` and the helpers present, ILC still **fails
the build**, with `error IL1005: <method>: Method will always throw because: Failed to load type
'<type>' from assembly '<assembly>'`, and writes no object. Without the helpers it also fails,
but the only error is `Expected method 'ThrowTypeLoadException' not found …`, which hides the
real cause.

**Evidence:** on 2026-12-16 a scratch library type was removed after its caller had been
compiled, and ILC 11.0.0 was run on the caller against two corlibs. Without the helpers it
printed only the `Expected method` error; with them it printed the IL1005 error naming the
type. Both exited 1 with no object. The substitution is `TypeSystemThrowingILEmitter.EmitIL`
in `https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/tools/Common/TypeSystem/IL/Stubs/TypeSystemThrowingILEmitter.cs`. The signatures
follow `https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/nativeaot/System.Private.CoreLib/src/Internal/Runtime/CompilerHelpers/ThrowHelpers.cs`, and ILC checks only the
parameter count.

**Apply:** keep all nine in `DotKernel.Corlib`. Do not pass ILC an option that turns IL1005
into a warning, or the image would build and fail fast at run time instead.
