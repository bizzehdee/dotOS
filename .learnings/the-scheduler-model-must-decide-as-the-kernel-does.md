# A fault that only the scheduler model shows may be the model's

Established: 2027-01-01 (#232)

`tests/Host/Infrastructure/SchedModel.cs` decided after a wake only when `RunQueue.ShouldPreempt` said so. The kernel sets `PreemptRequested` after every wake, and the decision that
follows drops a running thread that is ahead of its share. In the model a program that slept often got 16 % of the CPU; in the kernel it got 46 %, and that before any change. A rule was written for it, and a
kernel scenario passed with the rule and without it, which is how it came out. The model now decides after every wake.

The other way round, the model did show that `Balance` moved a thread without charging the CPU it went to, because it had copied that from the kernel.

**Apply:** before changing the policy because of a number from the model, get the same number from a kernel scenario. Run a new test without the change, too.
