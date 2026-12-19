# A capability minted only to be sent must be closed after the reply, not before

Established: 2026-12-19

The kernel copies a capability in a reply into the caller's table while it delivers the reply. So the server's own
handle must still be valid when `Reply` runs, and a server that closes it in the method body sends nothing. After the
reply, the server's copy is only the caller's parent. Closing it moves the caller's copy up to its own parent
(`CapabilityTree.Close`), so the caller keeps it, and revoking the original still reaches it. If the server never
closes its copy, every such call costs it a capability for ever.

**Evidence:** #49. Name's `NewIdentity` mints a badged capability with `CapDuplicate` and returns it. #48's
`Lookup` had no such problem, because it returns a capability Name keeps anyway.

**Apply:** close such a capability once the reply has gone, with `IpcServer.ReleaseAfterReply(handle)` from the
implementation. `Serve` then replies, closes it and receives, instead of `ReplyRecv`. This applies to any method that
returns a capability made only for that reply.
