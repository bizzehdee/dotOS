# A driver's bug ends its process: there is nothing to catch

Established: 2026-12-21

The user corlib defines `Exception` and nothing derived from it, and nothing in user mode catches one: a failure in the
runtime calls `RuntimeFailure.Now`, which logs the reason and ends the whole process with exit code 255
(`ExitCodes.RuntimeFailure`). `RuntimeFailure` is internal to the runtime, so safe code (drivers, apps, subsystems) cannot
call it either.

So the driver SDK reports two kinds of failure differently:
- what the kernel or hardware refuses comes back as a `Status` (`QuotaExceeded`, `NotImplemented`, `TimedOut`);
- a driver's own bug (an access outside a register window, a misaligned one, a port outside its range, a buffer used
  after `Close`) ends the process from inside the runtime's trusted primitives, where the check lives.

**Evidence:** #53. `PortRegisterBlock` in `DotKernel.Drivers` could not call `RuntimeFailure` (CS0122), which moved the
port checks into the runtime's `PortWindow`. The `driver-sdk` runs see each bad access end `edu-driver` with 255.

**Apply:** put any check that must stop a safe program in the trusted runtime; return a `Status` for everything a caller
can handle. A test of a bug path runs the program again and checks its exit code, and that it never printed that it
carried on.
