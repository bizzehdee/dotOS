# String.Ctor must have a body; ILC ignores [RuntimeImport] on it

Established: 2026-12-16

ILC compiles `new string(c, n)` to a call to the corlib's static `String.Ctor(char, int)`, by its
mangled name `String__Ctor`. If `Ctor` is declared `extern` with `[RuntimeImport("…")]`, ILC does not
redirect the call to the import: the link fails with `undefined symbol: String__Ctor`.

**Evidence:** the M3 runtime helpers task on 2026-12-16; lld reported the undefined symbol for x64
until `Ctor` was given a body that calls a separate `[RuntimeImport("DkNewString")]` method.

**Apply:** give every method ILC calls by name a managed body, and put the `[RuntimeImport]` on a
separate method it calls.
