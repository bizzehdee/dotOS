# The direct map aliases the kernel image's frames

Established: 2026-12-16

Limine lists the loaded kernel image as an `ExecutableAndModules` entry in the memory map. A direct
map that covers that entry gives every page of the kernel's code and read-only data a second mapping.
W^X checked per mapping (`MapResult.WriteAndExecute`) does not catch it: the image mapping is
read+execute, and the direct-map alias is read+write, no-execute. Together they let code be
written through one mapping and run through the other. Read-only kernel data, such as the stack
cookie's page, is writable the same way.

**Evidence:** bug #112, found on 2026-12-16 by reading `KernelAddressSpace.InDirectMap`. The
`write-code-alias` scenario wrote to a kernel function through the direct map without a fault when
that pass was made read-write, and faulted with `permission denied` once it was read-only.

**Apply:** any mapping that can reach a physical page of the kernel image must be read-only.
Before adding a mapping of physical memory (a new window, or a user mapping of a frame), check which
memory-map types it covers.
