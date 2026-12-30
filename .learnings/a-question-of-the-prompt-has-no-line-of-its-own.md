# A test cannot wait for the line of a question

Established: 2026-12-30 (#223, #224)

The trusted prompt writes its question without a newline, and the answer ends the line. `ExternalProcess` collects QEMU's output line by line, so a test sees the
question only once it is answered. One that waited for it typed its command again after 60 seconds, into the prompt.

**Apply:**
- With a screen, wait until the screen shows the question and its buttons (`PermissionTests.AnswerAsync`).
- Without one, send the command and then the answer until what follows is seen (`FetchTests`). An answer that comes too early goes to the shell, which knows no such command.
- For its first second the prompt takes no answer, in text mode and on the desktop.
- Every app that opens the network asks. A test that is about something else runs `app allow <app> <permission>` first.
