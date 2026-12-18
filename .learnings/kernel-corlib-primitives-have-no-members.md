# The kernel's primitive types have no members

Established: 2026-12-16

`DotKernel.Corlib` declares `Int32`, `UInt64` and the other primitives as empty structs
(`src/Corlib/System/PrimitiveTypes.cs`). `int.MaxValue`, `ulong.MaxValue` and friends do not
exist in the kernel build (CS0117), though the same code compiles against the BCL in `tests/Host`.

**Evidence:** the first kernel build of the #11 DWARF and ELF code failed with CS0117 on three
`MaxValue` uses that the host tests had compiled and run.

**Apply:** code compiled into both the kernel and `tests/Host` uses only what both corlibs have.
Spell limits as local constants (`0xFFFF_FFFF_FFFF_FFFF`) or as `~x` for "the room above x", and
build the kernel (not only the host tests) before calling pure code done.

**Update (2026-12-18, #44).** The primitives now have the BCL's common members (`MinValue`, `MaxValue`, `Equals`,
`CompareTo`, `ToString`, `TryFormat`, `TryParse`), so `int.MaxValue` compiles in the kernel too. The rule still holds for
everything else: the corlib is a subset, and shared code must compile against both corlibs and be built for the kernel.
Members that call into the user runtime (string hashing, number parsing failures through `FailFast.Because`) would fail
the kernel's link if kernel code reached them.
