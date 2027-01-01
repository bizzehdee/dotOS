# How .NET writes float and double

Established: 2027-01-01 (#121)

Asked of .NET 11 itself, as older descriptions say otherwise:

- A number exactly in the middle is rounded to the even digit in `F`, `E` and `G`: `0.5` as `F0` is `0`, `2.5` is `2`, `0.125` as `F2` is `0.12`. Most decimal
  fractions are not exactly in the middle: `0.15` is a little less.
- Without a format an exponent is written from 1E+17 on for `double`, and from 1E+09 on for `float`. Older versions began earlier.
- `G` with a number writes one as soon as there are more digits before the point than that number.

**Apply:** tests of text compare with what .NET gives, in `tests/Host/FloatTextTests.cs`. Do not write expected values from memory.
