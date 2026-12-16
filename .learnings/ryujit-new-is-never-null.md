# RyuJIT treats the result of `new` as never null

Established: 2026-12-16

RyuJIT marks the result of an allocation (`GT_ALLOCOBJ`, and the helper call behind `new`) as never
null, and may remove a later `if (obj == null)` as dead code. An allocation helper that returns null
on exhaustion therefore cannot be handled by the caller.

**Evidence:** the design review for the kernel heap (M2 #15) on 2026-12-16, which led to `new`
panicking on exhaustion and the failable path being deferred to M7. Not demonstrated in this
repository by a failing build. RyuJIT's non-null treatment of allocation results is long-standing
JIT behaviour.

**Apply:** never make `RhpNewFast` or the array helpers return null. A failable allocation must
decide before `new` runs (a reservation or quota), or use an API that is not `new`.
