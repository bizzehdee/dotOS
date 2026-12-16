# Limine's direct map is executable; the kernel's own is not

Established: 2026-12-16

Limine maps its higher-half direct map, and its identity map where it has one, read-write-execute
("These mappings are supervisor, read, write, execute (-rwx)"). Until the kernel switches to its own
page tables, every byte of RAM is executable at its direct-map address, so W^X holds only for the
kernel image.

**Evidence:** `research/sources/limine-protocol-877c2d4/PROTOCOL.md`, "Memory Layout at Entry".

**Apply:** `Core/Mm/KernelAddressSpace.cs` maps the direct map read+write and never executable,
and switches before anything else uses physical memory. Keep the switch early. Do not reuse Limine's
tables, or copy entries from them, for anything that must stay after boot.
