# A lending chain is guarded by its entity's CPU lock, and only a settled loan can be recalled

Established: 2026-12-18 (#40)

A call lends the caller's scheduling entity down a chain of servers (#39). Each change to that chain is made by
the thread that holds the entity, under its own CPU's lock, and that CPU is the one the entity is on:
`HandOver`, `ParkLoan`, `ReturnLoan` and `ReturnLoanOnExit` (now `EndCallOnExit`). The blocked threads further up
the chain (`Entity == null`, waiting for a reply) are touched by no one else. So code outside the chain, such as
the reaper recalling a killed caller's entity (`Scheduler.Recall`), can read and rewrite the whole chain from the
holder (`entity.Runner`) up through `Lender` links under that one lock. No global lending lock is needed, and the
ping-pong fast path keeps its per-CPU locks.

That holds only while the loan is **settled**, meaning `holder.Entity == entity`. In transit the entity belongs to
no thread's CPU:
- parked in a CPU's `LoanEntity`;
- published to a borrower that has not adopted it (`LoanPending`);
- taken by `TakeLoan` before `Borrow`;
- handed over and not yet placed (the holder is `Ready`, unqueued and not current).

In each of these, `entity.Runner` still names the lender, or `entity.Cpu` is about to change. A recall must spot
this and try again later, never act on it. Each of these states ends without help.

The raw thread pointers between partners (`ReplyTo`, `Lender`) are not reference-counted. A caller may exit only
once no server still names it, so the reply needs a back-link (`ReplyFrom`), and both are changed together under
`IpcCalls.ReplyLock`. Then a recall or a kill can clear the server's `ReplyTo` before the caller exits. Without the
back-link, a server's later `Reply` would read a freed thread.

**Evidence:** `user-kill` recalled entities from blocked, queued and running holders across three x64 runs on
2026-12-18 (a temporary log line in `RecallLocked`), and passes twice per run on x64, arm64 and riscv64 with equal
free frames.

**Apply:** new code that moves a lent entity, or reads a lending chain from outside it, does so under the lock of
`entity.Cpu`, re-checks `entity.Cpu`, `entity.Runner` and `holder.Entity` after taking it, and gives up on a loan in
transit. New links between threads either take a reference or are paired with a back-link under one lock.
