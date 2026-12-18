# ILC's thread statics differ per architecture

Established: 2026-12-18

ILCompiler 11.0.1 compiles `[ThreadStatic]` differently by target, for a single-module image built
without `--nativelib`:

- **x64 and arm64:** "inlined" thread statics. A 24-byte TLS symbol `tls_InlinedThreadStatics`
  (storage object, next, type manager) is read through general-dynamic TLS: `R_X86_64_TLSGD` with a
  call to `__tls_get_addr`, or `R_AARCH64_TLSDESC_*`. `ld.lld -pie --no-dynamic-linker` relaxes both
  to local-exec, so the image keeps only RELATIVE relocations and needs no `__tls_get_addr`. When the
  slot is null the code calls `ThreadStatics.GetInlinedThreadStaticBaseSlow(ref slot)`, which must
  allocate an object of the MethodTable in ReadyToRun section 202 (ThreadStaticRegion), entry 0, and
  store it in the slot.
- **riscv64:** no TLS at all. Every access calls `ThreadStatics.GetThreadStaticBaseForType(moduleData,
  index)`, and the runtime must find the current thread's storage for that type index itself.

Section 202 is an array of absolute MethodTable pointers, one per type index.

**Evidence:** a scratch program with an int and an object `[ThreadStatic]`, compiled for all three
targets on 2026-12-18: the relocations in `llvm-readelf -r` of each object and of the linked image,
and `llvm-nm` (`__THREADSTATICS…`, `__ThreadStaticRegion`, `tls_InlinedThreadStatics`). Sources:
`https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/TlsRootNode.cs`
and `…/src/coreclr/nativeaot/System.Private.CoreLib/src/Internal/Runtime/ThreadStatics.cs`.

**Apply:** the user runtime keeps a per-thread record reachable from TLS on every architecture
(`dk_current_thread_slot`), since riscv64 has no other way to find the current thread. The GC must
treat both the TLS slot (x64, arm64) and the per-thread array (riscv64) as roots. Check again after
an ILCompiler bump: if riscv64 gains inlined thread statics, its path changes.
