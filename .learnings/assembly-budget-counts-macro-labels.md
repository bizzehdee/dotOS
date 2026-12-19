# The assembly budget counts a macro's label as an instruction line

Established: 2026-12-19

`AssemblyBudgetTests` drops labels that match `^([A-Za-z_.$][\w.$]*|[0-9]+):`. A label made from a macro argument,
`\name:`, does not match, so each such line counts as one instruction line in the macro's body.

**Evidence:** #54. The x64 `Ports.S` rewritten as two macros, each defining its function's label as `\name:`, counted 15
lines where 13 instructions and invocations were expected.

**Apply:** expect one extra line per macro that defines a label from an argument. Changing the counter would shift every
architecture's budget, so do it only with all three budgets lowered to the new counts in the same change.
