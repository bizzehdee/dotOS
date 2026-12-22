# What a conservative collector over DotKernel's suspension needs

Established: 2026-12-18

Things the user-mode collector (#43) needed that the design did not show:

- **Clear the stack below the collector.** Frames of calls that have returned leave object addresses in memory below the
  caller's sp. The collector's own frames are pushed over them and do not write every slot, so a scan of the collecting
  thread's stack found a dropped `object[]` that way and kept three 1 MiB arrays alive. Zeroing 8 KiB below the collector
  before it runs (as Boehm's `GC_clear_stack` does) fixed it.
- **Retry a suspended thread's state.** `ThreadSuspend` returns as soon as the thread is blocked in the kernel. If its
  wait then ends (a futex timeout), it runs kernel code on its way to stopping, and for that moment `ThreadGetState`
  gives `WouldBlock`, because the thread is neither blocked nor stopped. A collector that skipped it freed objects held only
  by the main thread. The collector now retries the read until it succeeds. The only thread it may skip is one that has
  not yet taken its start delegate, because nothing is live on its stack and the delegate is a record root.
- **A thread suspended before it first ran** gives `WouldBlock` for as long as it stays suspended: it has no saved user
  frame. Retrying does not help; only running it does (#61, forced on arm64 6 of 6).
- **The frozen-object region ends in padding.** ILC's section 206 is objects one after another, each an 8-byte header and
  its contents, then zero padding (8 bytes in the images seen), so a walk must stop at a zero MethodTable word.

Also: GCDesc "half-word" items in the repeating series are 32 bits each on a 64-bit target, not 16.

**Evidence:** `user-gc` (the dropped large objects kept their pages until the stack was cleared); `user-gc-stress`
(`Thread.Join` faulted reading a freed `Thread` object until the retry); a dump of the x64 kernel-tests frozen region; the
host test `DecodesEveryGcDescShape`, which failed with 16-bit items.

**Apply:** keep these when changing `src/User/Runtime/Gc/`. Every new kind of runtime-held reference needs a root.
