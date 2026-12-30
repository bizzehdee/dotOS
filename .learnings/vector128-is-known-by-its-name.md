# The compiler knows Vector128 by its name

Established: 2026-12-30 (#100)

ILC replaces the members of a type called `System.Runtime.Intrinsics.Vector128` in the corlib with SSE and NEON instructions, if the type and the members have
`[Intrinsic]`. The bodies written in C# are used on riscv64, and `IsHardwareAccelerated` becomes true elsewhere although its body says false. Nothing has to be
set for the compiler, as the baselines (x86-64-v2, armv8-a) have both.

- A member without the attribute, or whose name or parameters differ from .NET's, compiles to the slow body without a word. Look at the listing:
  `llvm-objdump -d out/x64/user/obj/<program>.o` has to show `pmullw`, and for arm64 `mul v0.8h`.
- `VectorCheck` puts the same values through .NET's type on the host and through ours in the guest, and compares one number. Add new members there.
- Our corlib has no `typeof` for generic code; `default(T) is sbyte` does it.

**Measured** (one full-HD frame, one core of a PC): blending 8.8 to 1.9 ms and 6.2 to 1.6 ms, copying a window 0.67 to 0.25 ms, text 3.3 to 2.5 ms. Letters are
too narrow to gain more. `Vector256` gave 0.4 ms more in the best case.

**Apply:** write the loop for four pixels with `Vector128.Create(span)` and `CopyTo(span)`, which are checked, and the rest one by one. Test it against the scalar
version with every length from 0 to 19 and every start.
