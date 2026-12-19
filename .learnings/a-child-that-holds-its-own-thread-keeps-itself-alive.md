# A child that never ran but holds its own thread's capability keeps itself alive

Established: 2026-12-19

`Process.Adopt` takes a reference on the process for each of its threads for as long as the thread lives. A thread
that was created but never started never ends, so that reference is only given back when the thread object goes.
The runtime's loader grants a child a capability to its own main thread (and to its own process). If the child never
starts, its table holds its thread, the thread holds the process, and the process holds the table: closing the
creator's capabilities frees nothing. A process that did run is safe, since the reaper closes its table when its last
thread ends.

**Evidence:** reading `Process.Adopt`, `TryThreadStarted` and `Unreferenced` while writing #48's loader, 2026-12-19. No
run has leaked yet: the loader revokes before it closes.

**Apply:** a creator that gives up on a child it never started revokes the capabilities it derived into the child
(`CapRevoke` on its own process and thread capabilities) before closing its own (`ProgramLoader.Discard`). The same
holds for any capability granted into a process that may never run.
