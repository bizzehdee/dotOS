# In the shell's and the desktop's test, Init does not listen to Power

Established: 2026-12-31 (#109)

In the scenarios `shell` and `desktop` Init first waits for the shell to end so many times, and only then for what Power asks. The shell of `shell` has no Power at all. `power suspend`, `cpu off`
and `power profile` therefore do nothing there, or are never answered.

**Apply:** test these on a copy of `out/disk.img`, the image that people start (`StartTestImage` without a scenario), as `PowerTests` and `SleepTests` do.
