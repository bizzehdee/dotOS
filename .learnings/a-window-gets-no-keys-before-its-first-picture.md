# What is typed before a window's first picture goes nowhere

Established: 2026-12-30 (#218)

A window gets the keyboard with its first picture, and only when nobody typed since the app asked for its session: a new window must not take what somebody is
typing elsewhere. A test that sees "is open" in the log and types at once therefore locks the window out, if the app logged that before it showed anything.
Three tests failed like that in 1 of about 5 runs, each time on another architecture.

After a start Display also covers the screen and drops all keys until it has read its settings, as the screen could be locked. That is some seconds after the
system volume is mounted. It logs `knows whether there is a lock` then.

**Apply:** a program calls `window.Show()` before it logs that it is open. Integration tests use `PersonAtScreen`, which waits for the lock line, and
`OpenLauncherAsync`, which waits until the launcher is on the screen.
