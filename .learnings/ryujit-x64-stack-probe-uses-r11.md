# RyuJIT's x64 stack probe takes r11, and rsp moves

Established: 2026-12-18

Before a frame larger than 0x3000 bytes, RyuJIT's x64 code calls `RhpStackProbe` with **r11** holding the frame's lowest
address (the value rsp is about to take); rax holds whatever it held. The helper must touch one word on each page from
the page below rsp down to r11's, in order, keep r11, and return with rsp unchanged; NativeAOT's moves rsp down as it goes
and restores it through rbp. arm64 and riscv64 probe inline and need no helper. Assuming rax was the limit, the first
version probed from rsp to address 1 and faulted on the stack's guard page.

**Evidence:** `ld.lld: undefined symbol: RhpStackProbe` once a function held two 1 KiB `IpcWriter`/`IpcReader` values
(#46); then a page fault in the helper with rax = 1 and r11 a plausible frame bottom. Source:
`https://github.com/dotnet/runtime/blob/main/src/coreclr/runtime/amd64/MiscStubs.S` (the file has moved since v11.0.1).

**Apply:** a helper ILC names has its own register contract: read the runtime's assembly before writing one.
