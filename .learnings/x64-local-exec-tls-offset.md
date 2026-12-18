# lld's x64 local-exec TLS offset is alignUp(memsz, p_align)

Established: 2026-12-18

On x64 (TLS variant II), lld resolves every local-exec TLS reference as
`symbol offset - alignUp(p_memsz, p_align)` from the thread pointer, using the template's own
alignment. A loader that rounds the block up to 16 first, and puts the data at the block's start,
places the data up to 15 bytes below where code looks for it whenever `p_memsz` is not a multiple of
16. ILC's thread-statics template is exactly that case: `p_memsz` 0x18 or 0x20, `p_align` 8.

The thread pointer can still be aligned to 16 for the control block: put it at `alignUp(memsz, 16)`
from the block's start, and the data at that minus `alignUp(memsz, p_align)`.

arm64 (variant I) uses `alignUp(16, p_align)` after the thread pointer and riscv64 uses 0, which
`TlsLayout` already matched.

**Evidence:** bug #117. The host test `InitLoaderTests.LaysOutTlsByVariant` had encoded the wrong
layout (24 bytes aligned to 8: thread pointer 32, data 0). lld's `getTlsTpOffset` (`EM_X86_64`) in
`lld/ELF/InputSection.cpp`.

**Apply:** any code that lays out an x64 TLS block (`Core/Elf/TlsLayout.cs`, shared by the kernel and
the user runtime) must keep this relation; the host test checks it.
