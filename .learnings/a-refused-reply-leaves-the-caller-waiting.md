# A reply the kernel refuses leaves its caller waiting

Established: 2026-12-19

`Reply` and `ReplyRecv` check the reply (`IpcCalls.Prepare`) before handing it over. A capability slot naming a handle
the server does not hold, or one without `Transfer`, fails the whole call with that status. The reply stays pending
(`ReplyTo` is kept). The caller stays blocked until the server answers again. If the server receives another call, the
pending reply is dropped and the first caller gets `PeerDied`. If no other call comes, the caller waits for ever.

**Evidence:** #124. `name-tests`' first `Lookup` of an unknown name hung on x64. The generated dispatcher wrote the
unset `out Endpoint` (handle 0) into the reply, `Prepare` refused 0 as `InvalidHandle`, and `IpcServer.Serve` went back
to receiving. Init and Name then waited until QEMU's timeout.

**Apply:** a server must answer a refused reply again, with nothing the kernel can refuse. `Serve` sends the status
alone. Since #124 the kernel treats a 0 slot as empty. A hand-written server loop needs the same retry.
