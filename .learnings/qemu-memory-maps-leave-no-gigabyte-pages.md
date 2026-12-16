# Under QEMU, the direct map gets no 1 GiB pages

Established: 2026-12-16

With 1 GiB of RAM, none of the three QEMU machines leaves a whole, aligned GiB to map in one page.
On x64, RAM starts at 0 with holes below 1 MiB and near 2 GiB. On arm64 and riscv64, RAM is the
aligned GiB at `0x4000_0000` or `0x8000_0000`, but the framebuffer (left out of the direct map until it
gets its own cache mode) and reserved firmware regions sit inside it. The boot report shows
`0 1 GiB + ~510 2 MiB + some 4 KiB pages` on all three.

**Evidence:** the `page tables:` boot lines on x64, arm64 and riscv64 on 2026-12-16. The code paths
for 1 GiB pages are covered by `PageTableEditorTests` only.

**Apply:** do not read "no 1 GiB pages" in the boot log as a bug. To exercise them in QEMU, give the
machine more RAM (`-m 4G`).
