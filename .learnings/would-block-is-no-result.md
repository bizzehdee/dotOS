# WouldBlock is no result to pass on

Established: 2026-12-31 (#109)

Calls that take long are asked for in one call and collected with another, which gives `WouldBlock` until there is an answer. If the result itself is `WouldBlock`, whoever asked waits for ever.
A volume gives it when it has three calls already, so a flush under load brought it into the result of a suspension: 17 of 30 runs with five guests at once, and none alone.

**Apply:**
- Whoever collects a result turns `WouldBlock` into a retry or another status before it goes into an answer.
- Run what waits for other services several times at once (`many.sh`): alone they are never busy.
