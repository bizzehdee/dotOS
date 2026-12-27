# Two copies of a choice go last when what they name is removed

Established: 2026-12-26

`TwoCopies` keeps a small file as `name.a` and `name.b`; the newest whole one counts. That makes a change atomic, but removing the pair is not: with
the newer one gone, the older one counts again. Package first removed an app's directory in the order of its listing, with `choice.a` and `choice.b`
before the versions. After a loss of power in between, the older choice named a version whose files were half gone.

For the same reason a number that the choice on disk still names must not be given out again: a disk may write a new version's files in any order.

**Evidence:** #78. `PackageStoreTests.ALossOfPowerLeavesTheOldOrTheNewVersionWhole` cuts every change at every write, and failed for the removal.

**Apply:** say in the choice that nothing is current, remove what it named, flush, and only then remove the two copies. Test each multi-step change on
disk with a cut at every write.
