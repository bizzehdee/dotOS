# ILC leaves a ___cctor symbol for each static constructor it could not run

Established: 2026-12-16

When ILC cannot preinitialise a type's statics at compile time, the image keeps the type's static
constructor as `<mangled type>___cctor`, a `__GetNonGCStaticBase_<type>` (or GC) stub that calls
`ClassConstructorRunner.CheckStaticClassConstructionReturn…StaticBase`, and an entry in
`__type_to_cctorContext_map`. A type ILC preinitialised has none of these. So the symbol table alone
says which static constructors would run at run time.

**Evidence:** `out/x64/kernel.elf` on 2026-12-16, while the `runtime` scenario had `LazyStatics` (an
initialiser reading `KernelHeap.Ready`): `llvm-nm` listed
`DotKernel_Kernel_DotKernel_Core_Boot_LazyStatics___cctor` and
`__GetNonGCStaticBase_DotKernel_Kernel_DotKernel_Core_Boot_LazyStatics`, and the stub at the start of
`.text` jumped to the runner. With `LazyStatics` removed, no `___cctor` symbol remained.

**Apply:** `StaticConstructorTests` relies on this. So that a renaming cannot make it pass without
checking anything, it first requires the probe's deliberate one (`StaticWithConstructor___cctor`) in
`probe.o`. An `_lsda0…___cctor` data symbol accompanies each and is not a second type.
