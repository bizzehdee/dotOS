# The riscv64 JIT's volatile read is not an acquire

Established: 2026-12-17

.NET 11's riscv64 JIT (built from `dotnet/runtime` v11.0.1 by `build/lib/clrjit.sh`, a community
target) compiles `Volatile.Read` and every `volatile` field read as `fence rw, rw` followed by the load,
with no fence after it. Under RVWMO the fence orders earlier accesses before the load, but nothing stops
a later load or store being performed before it, so the read is not the acquire the .NET memory model
promises. A lock or flag spun on with `Volatile.Read` alone could let the critical section read stale
data. `Volatile.Write` (`fence rw, rw; sw`) is a correct release.

Its compare-exchange is `lr.w.aqrl` … `sc.w.aq`. The ISA says an SC with `aq` but not `rl` orders no
more than a plain SC (the JIT's source means `.rl`), so on riscv64 `Interlocked.CompareExchange` is an
acquire (through the LR) but not a full fence. `Exchange` and `Add` are `amo*.aqrl`, which are.

x64 (TSO) and arm64 (`ldar`) volatile reads are acquires.

**Evidence:** a probe build on 2026-12-17: `Volatile.Read(ref *flag); return f + *data;` compiled to
`fence rw, rw; lw a0, 0(s1); lw a1, 0(s2)` on riscv64. `LockCodeGenerationTests` failed with the
riscv64 `LoadAcquire` reduced to `Volatile.Read`, and passes with `Interlocked.MemoryBarrier()` after it.
The JIT sources are at `https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/jit/` (`codegenriscv64.cpp`,
`emitriscv64.cpp`).

**Apply:** kernel code reads with `HalCpu.LoadAcquire`, never `Volatile.Read` or a `volatile` field
(analyzer DK0006); do not rely on riscv64 `CompareExchange` as a full fence. Re-check the
disassembly after any ILCompiler or riscv64 JIT bump: if the JIT fixes this, `LoadAcquire` on riscv64
can become `Volatile.Read`.
