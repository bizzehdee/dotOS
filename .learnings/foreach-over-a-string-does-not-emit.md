# foreach over a string does not emit against the corlib

Established: 2026-12-21

A user program with `foreach (var c in someString)` fails to compile with `CS7038: Failed to emit module: Unable to
determine specific cause of the failure`, and nothing names the line. An indexed `for` loop over `text.Length` and
`text[i]` compiles. The cause is not verified: the likely one is that the compiler lowers a string `foreach` through the
indexer's metadata name `Chars`, which `System.String`'s indexer in the corlib does not carry.

**Evidence:** #51. The Device subsystem's project failed with CS7038; stubbing files one at a time narrowed it to
`DriverIndex.cs`, and replacing its one `foreach` over a string with a `for` loop fixed it.

**Apply:** loop over a string's characters with `for` and the indexer. When CS7038 appears with no cause, bisect by file
and look for a construct the corlib may lack.
