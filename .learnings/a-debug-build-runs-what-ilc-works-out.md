# A debug build shows what ILC's optimiser hides

Established: 2027-01-02 (#200)

- **Every local needs both halves.** With the C# compiler's optimiser off and ILC without `-O`, all 13 parameters and locals of a sample method had a place in the debug
  information on x64, arm64 and riscv64. Unoptimised IL with `-O` kept 7 or 8.
- **Without `-O` ILC runs far more static constructors in the program** (`-O` implies `--preinitstatics`). Those of a class that is generic over reference types are fat pointers:
  shared code with the type beside it. An optimised program has them too, only seldom (#262).
- **Frames are large and mostly unwritten**, so the collector, which takes every word of a living frame for a reference, finds what older frames left there (#263).
- **Never set `Optimize` with `-p:`.** It goes on to every referenced project and into the same `bin/Release`, and the next ordinary build sees no change. `-c Debug` has directories
  of its own.

**Finding who ended the program:** calls to `FailFast.Fail` go to the managed symbol, so replacing the exported `RhpFallbackFailFast` at the link catches none of them. Writing a jump over the
function's first bytes in the linked image does.
