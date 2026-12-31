# Limine takes the memory nodes out of the device tree

Established: 2026-12-31 (#103)

The Limine protocol says it in a note of the Device Tree Blob feature: `memory@...` nodes are removed, use the memory map. With them goes `numa-node-id` of the memory, while the CPUs' and `/distance-map`
stay. On a machine without ACPI the kernel therefore knows which node each CPU is on, but not which memory is.

**Evidence:** QEMU's own blob (`-machine dumpdtb=`) has `memory@80000000` and `memory@a0000000` with two `-numa` nodes; the kernel's copy has none.

**Apply:** do not look for memory in the device tree. The device tree that Device gets has none either.
