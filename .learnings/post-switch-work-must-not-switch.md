# Work done after a context switch must not switch again

Established: 2026-12-17 (#39)

After every switch, the thread that resumes runs `Scheduler.FinishSwitch` on its own stack: it frees an exited
thread's stack, places a displaced thread, wakes a joiner and, since #39, publishes a deferred scheduling-context
loan. If any of that calls `Wake`/`Place` with the normal "switch now if the placed thread should run here"
behaviour, the resumed thread switches out from inside `FinishSwitch`. When it next resumes, it is still inside
that frame chain, and if it is preempted the same way again, one more `Place → PreemptIfRequested → Schedule →
UnlockAfterSwitch → FinishSwitch → Wake` chain stays on its stack each time, until the 16 KiB kernel stack
overflows.

A rare event (a displaced thread, a joiner) hides this. Anything published in `FinishSwitch` on every IPC round
trip overflows within a few hundred round trips.

**Evidence:** `ipc-pingpong-deferred` on x64 with `-smp 4` panicked with `kernel stack overflow` (#DF) on
2026-12-17. The backtrace repeated `Place+0x162`, `UnlockAfterSwitch+0x3d`, `FinishSwitch+0xd2` and `Wake+0x151`.
The disassembly showed `Place+0x162` returns from `call PreemptIfRequested`, `PreemptIfRequested` tail-jumps to
`UnlockAfterSwitch`, and `FinishSwitch+0xd2` returns from `call PublishLoan`. After the change below, the same run
completed 100,013 deferred round trips.

**Apply:**
- `FinishSwitch` calls `Place(…, switchHere: false)` and `Wake(…, switchHere: false)`. These only set
  `PreemptRequested`.
- `FinishSwitchAndPreempt`, used by `UnlockAfterSwitch` and `ThreadEntry`, takes a requested switch in a loop at its
  own depth.
- Keep any new post-switch work on that rule.

**Addendum (2026-12-18, #118, not a bug).** The idle thread can reach `WaitForInterrupt` with `PreemptRequested` set, and
a log there fires often under load. That is benign: a local wake from the post-switch work is already taken by
`FinishSwitchAndPreempt`'s loop before `UnlockAfterSwitch` returns, so the flag at the halt was raised by another CPU's
`Place`, whose reschedule IPI is pending and ends `sti; hlt` at once. Do not read a set flag at the halt as a lost wake.
