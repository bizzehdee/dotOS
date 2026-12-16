# C# 15's updated-memory-safety-rules feature is not enforced by SDK 11.0.100 or 11.0.101

Established: 2026-12-16

Plan section 4 has trusted-core projects pass `<Features>updated-memory-safety-rules</Features>`.
The C# compiler in SDK 11.0.100 accepts the flag and silently ignores it. Roslyn ignores
feature names it does not know.

**Evidence:** on 2026-12-16, a library with `public static unsafe void Danger() {}` and a
safe method calling `Danger()` compiled with 0 errors with and without
`-p:Features=updated-memory-safety-rules` (`LangVersion` preview, `AllowUnsafeBlocks` true).
Under the updated rules, that call must be an error. Re-run on SDK 11.0.101 on 2026-12-16
with the same result: 0 errors both ways.

**Apply:** do not count on the flag for any audit. Re-run the two-line probe after each SDK
upgrade before adding it to the kernel's build settings. The hard memory-safety guarantee
(plan P2) comes from `AllowUnsafeBlocks=false` and `DotKernel.Corlib.Safe`, which do not
depend on it.
