# GC static bases are unusable until start-up code processes them

Established: 2026-12-16

A class with a reference-type static that ILC could not preinitialise gets a GC static base cell in
ReadyToRun section 201, which holds a 32-bit relative pointer to the statics' MethodTable with bit 0
set, not an object. NativeAOT's start-up code (`StartupCodeHelpers.InitializeStatics`) allocates the
object and overwrites the cell. Without that, the first access dereferences the raw cell: the kernel
faulted reading `0x791`, which is the cell's relative offset `0x789` plus 8. The C# compiler creates
such statics itself, for example the cache of a method-group delegate in the nested `<>O` class.
Statics that hold string literals are preinitialised and do not need this
(`ilc-preinitialises-literal-reference-statics.md`).

**Evidence:** the `runtime` scenario on all three architectures on 2026-12-16 faulted in its
`Transform doubler = Double;` until `Core/Rt/RuntimeStartup.cs` initialised section 201 at boot.

**Apply:** `RuntimeStartup.Initialise` must run before any other kernel code. A near-null fault whose
address is a small offset plus 8, in code reading `__GCSTATICS…`, means a GC static base was read
before start-up.
