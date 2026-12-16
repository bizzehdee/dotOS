# Static abstract interface members need a RuntimeFeature constant

Established: 2026-12-16

The C# compiler accepts `static abstract` (and `static virtual`) interface members only when the
system module declares `System.Runtime.CompilerServices.RuntimeFeature.VirtualStaticsInInterfaces`.
Without it, every HAL contract fails to compile with CS8919 ("Target runtime doesn't support
static abstract members in interfaces"). The constant's value is not read, only its presence.

**Evidence:** building the kernel with the constant removed, 2026-12-16: `error CS8919: Target
runtime doesn't support static abstract members in interfaces.`

**Apply:** keep the constant in `src/Corlib/System/Runtime/CompilerServices/RuntimeFeature.cs`.
Each C# feature that needs runtime support has such a constant; add the matching one before using
the feature in the kernel.
