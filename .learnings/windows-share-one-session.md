# When a shared handle is replaced, tell everybody who has it

Established: 2026-12-30 (#218)

An app's windows share one session at Display. After Display restarted, the first window got a new session and closed the old one. If that worked at the first
try, the next window still asked through the closed handle and got `InvalidHandle`, which counted as lost for good: the desktop came back without its bar.
Usually the first try gave `WouldBlock`, so both windows had noticed by then. It happened in 1 of 15 runs on riscv64 and never on the host, where a closed
endpoint gives `PeerDied`.

**Apply:** whoever closes a shared handle marks all its users (`EventLoop.Connect`). Handle values are used again, so a stale one can also reach something else.
Test a restart many times under load, not once.
