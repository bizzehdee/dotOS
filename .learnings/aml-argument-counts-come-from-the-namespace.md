# AML cannot be parsed without knowing what its names are

Established: 2026-12-22

A method call in AML is a name followed by its arguments, with no count and no end marker. How many terms to read
depends on what the name is, so a name that does not exist yet makes the rest of its block unreadable: guessing "no
arguments" reads the arguments as terms of their own, and runs them. A term can be passed over safely only when it has
a package length, or when every name in it is known or stands where only a name can (a target, `RefOf`, `SizeOf`).

**Evidence:** `AmlTests` loads a table with `Store (One, NONE)` between two devices. Passing over it needs the rule for
targets; without it the second device was lost.

**Apply:** `AmlEvaluation.TrySkipTerm` returns false rather than guess. Load tables in order (DSDT first), since an SSDT
calls what the DSDT declares. A new opcode needs its entry in `AmlOp.Terms` and, for targets, `AmlOp.IsSuperName`.
