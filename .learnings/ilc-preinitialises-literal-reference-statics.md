# Reference statics holding literals need no runtime support

Established: 2026-12-16

With no startup code and no GC, a static field of reference type still works when it holds a
string literal. ILC lays out the class's GC statics at compile time (`__GCStaticEEType_*` in
`.data`) and stores the literal there when the initialiser is a literal. Assigning a literal to
such a field at run time emits no write barrier either: string literals are frozen objects, not
on the GC heap, so RyuJIT stores them directly and no `RhpAssignRef` is demanded.

**Evidence:** two throwaway changes to `X64Cpu` on 2026-12-16. `static string s = "probe-vendor";`
read at run time printed `CPU: probe-vendor` under QEMU. `s = cond ? "a" : "b";` at run time
linked with no undefined symbol.

**Apply:** this does not extend to objects created at run time: a store of a heap reference goes
through `RhpAssignRef`, and a reference static that ILC cannot preinitialise needs its GC static base
made at start-up (`gc-static-bases-need-start-up-code.md`). Both work since M3 (#17).
