# ILC gives each T[] the interfaces of the corlib's Array<T>, in the array's own dispatch map

Established: 2026-12-18

ILC makes `System.Array<T>` the template for every single-dimensional `T[]`: each array type gets the interfaces
`Array<T>` implements, with their entries in **the array type's own dispatch map**. With no `Array<T>` (or one that
implements nothing), `IEnumerable<int> x = new int[3]` compiles but the interface call has nothing to find, and
`new List<string>(args)` (which enumerates its argument) fails at run time. An array's `RelatedType` is its element type,
not a base type, so dispatch must read the array's own map and then stop; NativeAOT's `DispatchResolve.cs` goes on to
`System.Array` (`GetArrayEEType`), which in this corlib implements nothing.

**Evidence:** `hello-app` (#47) failed with "interface call needs generic variance" on `new List<string>(args)`.
`InterfaceResolution.Resolve` skipped arrays entirely (`!current->IsArray`); adding `Array<T> : IList<T>, IReadOnlyList<T>`
alone did not help until the walk read the array's own map. Source: dotnet/runtime v11.0.1
`src/coreclr/nativeaot/Runtime.Base/src/System/Runtime/DispatchResolve.cs` (lines 54-57).

**Apply:** a new generic interface for arrays goes on `src/Corlib/System/ArrayOfT.cs`; `this` there is the array, so read
it with `Unsafe.As<T[]>(this)`.
