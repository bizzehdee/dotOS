# An IPC server owns every capability that arrives, read or not

Established: 2026-12-19

The kernel derives each capability in a message into the receiver's table during the transfer, before the receiving
thread runs (`IpcCalls.Transfer`). The handles in the receiver's IPC buffer are already its own. Nothing takes them
back if the server ignores them. A server that refuses a call, or reads fewer capabilities than were sent, keeps the rest
until it closes them or ends. So any client with a Send capability can fill the server's capability quota.

**Evidence:** #123. Before the fix, `user-ipc-generated` on x64 failed its new check: the server's `CapabilitiesUsed`
from `QuotaGet` grew after calls carrying capabilities to another protocol and to an unknown method.

**Apply:** a server must close every received capability it does not keep. `IpcServer.Serve` does this for calls that
never reach the implementation and for capabilities beyond what the method reads (`IpcReader.CapabilitiesRead`). An
implementation owns the capabilities its parameters received and must close the ones it refuses. A hand-written server
loop needs the same care.
