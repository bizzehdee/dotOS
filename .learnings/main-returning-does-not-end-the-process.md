# Returning from Main does not end a process

Established: 2026-12-21

When `Main` returns, the runtime ends only the main thread (`Start.Run` calls `ThreadExit`); a process lasts while any of
its threads does. A program with a helper thread that waits for ever (a repeat timer, an input reader, a test's IPC
server) therefore never ends, and whoever waits for it (Init, through Process) hangs.

**Evidence:** #56. The first `subsystems` run timed out: `subsystem-tests` printed its result and returned, but its test
device thread was still in `IpcServer.Serve`, so Init never saw it end; Input's repeat thread and Console's reader would
have done the same to those services.

**Apply:** a program with helper threads ends with `CurrentProcess.Exit(code)`, which ends every thread, as .NET's
`Environment.Exit` does. Threads that end on their own (ApiNative's per-app watchers) need nothing.
