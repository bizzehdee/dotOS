# On the host, `string.IndexOf(string)` is culture-aware and skips control characters

Established: 2026-12-21

.NET's `string.IndexOf(string)` with no `StringComparison` compares by the current culture. A culture comparison ignores
control characters such as ESC (0x1B), so searching for `"\u001b[7m"` can match at the wrong place, or match text with no
ESC in it. `IndexOf(char)` is ordinal.

**Evidence:** #60. `TrustedPrompt.Strip("plain \u001b[7mtext")` gave `"plain ext"` in the host tests: the culture match
started one character late and took the `t`.

**Apply:**
- In code shared with the host tests, search for strings ordinally: by hand, or with `StringComparison.Ordinal` where the
  user corlib has it.
- Above all, search ordinally for anything holding control characters.
