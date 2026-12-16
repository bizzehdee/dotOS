# ILC reads Nullable<T>'s fields by the runtime's names

Established: 2026-12-16

When code boxes or unboxes a `Nullable<T>`, ILC records where the value sits in the type's
MethodTable flags (`EETypeBuilderHelpers.ComputeFlagsEx`), and finds it with
`type.GetField("value")`. A corlib whose `Nullable<T>` names its fields otherwise (`_value`) makes
ILC crash with a `NullReferenceException` inside `ComputeFlagsEx`, with no mention of `Nullable`.

**Evidence:** extending the runtime helper probe with a `Nullable` box on 2026-12-16; the stack trace
pointed at `EETypeBuilderHelpers.cs` line 245, which reads `GetField("value"u8)` (dotnet/runtime
v11.0.1). Renaming the fields to `hasValue` and `value` fixed it.

**Apply:** keep the runtime's field names in `DotKernel.Corlib`'s `Nullable<T>`. When ILC crashes
in `EETypeBuilderHelpers` or another type-layout helper, compare the corlib type's field names with
the runtime's before suspecting anything else.
