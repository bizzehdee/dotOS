# A test that waits for lines does not see a question before it is answered

Established: 2026-12-30 (#213)

`ExternalProcess` reads QEMU's output by lines. The trusted prompt ends without a newline, so `WaitForLinesAsync` and `AskAsync` see it only once it has
its answer. `AskAsync` then types its command again, and the letters of the command are taken as the answer: an `n` in `run` and the Enter were a no.

**Apply:** with a screen, wait for the question there (`DesktopTests.CanAnswer`), then type the answer on the serial line. Without one, have the app print a line
before it asks, and type the answer with some delay.
