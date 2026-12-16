# x64: a leaf's PAT bit is bit 7 or bit 12, depending on the level

Established: 2026-12-16

In an x86-64 page-table leaf, the PAT bit (the high bit of the PAT index, with PCD and PWT) is bit 7
in a 4 KiB page-table entry, and bit 12 in a 2 MiB or 1 GiB leaf. In those, bit 7 is PS, the
page-size bit. A decoder that tells the two apart by testing bit 7 takes every 4 KiB page with the PAT
bit set (write-combining, PAT index 5) for a large page. It then reads bit 12, which is part of the
address, and gets the wrong type.

**Evidence:** the first cache-modes run on x64 on 2026-12-16 reported the framebuffer `uncached`.
Its 4 KiB leaves held index 5 (PAT + PWT), decoded as index 1. Passing the level to `DecodeFlags`
fixed it. Intel SDM Vol. 3A, "Paging-Structure Entries", tables for PTE versus PDE and PDPTE mapping
a page.

**Apply:** any code that reads x64 leaves must know their level: `IPageTableFormat.Address` and
`DecodeFlags` take it. `PageTableEditorTests` round-trips every cache mode at levels 0 and 1.
