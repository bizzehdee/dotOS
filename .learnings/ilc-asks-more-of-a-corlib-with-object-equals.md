# What ILC asks of a corlib once it has the BCL basics

Established: 2026-12-18

Adding ordinary BCL members to `DotKernel.Corlib` (#44) made ILC demand runtime pieces by name, each found only by a
failed build:

- **`Object.Equals` exists** → ILC injects `__GetFieldHelper(int, out MethodTable*)` into every struct it cannot compare
  by bits, and into every attribute with fields (`CompilerTypeSystemContext.GetFieldMethodOverrides.cs`). Its signature
  names `Internal.Runtime.MethodTable`, its body calls `MethodTable.Of<T>()` (a RyuJIT intrinsic) and, for attributes,
  reads `System.Runtime.CompilerServices.RawData.Data`. `ValueType` should declare the virtual and use it, as NativeAOT's
  does.
- **Unboxing stubs of shared generic structs** read `Object.m_pEEType` by that name and call
  `RuntimeHelpers.SetNextCallGenericContext` (always expanded).
- **A delegate to an interface method** (`comparer.Compare` as a delegate) calls
  `Delegate.InitializeClosedInstanceToInterface(object, IntPtr dispatchCell)`.
- **A lambda in shared generic code** reaches `InitializeClosedInstanceSlow` with a fat pointer; it needs the virtual
  `Delegate.GetThunk(int)`, which ILC overrides per delegate type (`ClosedInstanceThunkOverGenericMethod` = 3).
- **`EqualityComparer<T>.Default` and `Comparer<T>.Default`**: ILC replaces their private static `Create()` with the
  concrete comparer, looked up by name: `GenericEqualityComparer<T>`, `ObjectEqualityComparer<T>`,
  `NullableEqualityComparer<T>`, `EnumEqualityComparer<T>`, `StringEqualityComparer` and the `Comparer` set.

And the C# compiler (#45):
- it recognises a fixed-size buffer from another assembly only if the corlib has `FixedBufferAttribute`;
- it marks modules compiled with unsafe enabled with `System.Security.UnverifiableCodeAttribute` only if the corlib
  defines it, which the signing tool relies on.

**Evidence:** the build errors `Expected type 'Internal.Runtime.MethodTable'`, `Expected field 'm_pEEType'`, `Expected
method 'SetNextCallGenericContext'` and `Expected method 'InitializeClosedInstanceToInterface'`, in that order, on
2026-12-18. Sources at `https://github.com/dotnet/runtime/tree/v11.0.1/src/coreclr/tools` (`GetFieldHelperMethodOverride.cs`,
`ComparerIntrinsics.cs`, `NativeAotILProvider.cs`) and `…/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Delegate.cs`.

**Apply:** before adding a BCL feature to the corlib, look for what ILC generates around it; keep these names exact.
