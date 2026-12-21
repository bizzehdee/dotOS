# A running process outlives the process that created it

Established: 2026-12-21

Closing a creator's table does not end the processes it created. A process that has started lives until its last thread
ends, or until something holding its process capability kills it. When the Process subsystem dies, every program it
started keeps running. No one else holds their process capabilities, so no one can stop them or hear when they end, and
their quotas stay carved out.

**Evidence:** #58. Reading `Process.Adopt`, the reaper and `CapabilityTree.Close`, while planning to restart Process. The
supervision decision was then changed to treat Process's loss as core loss.

**Apply:**
- A supervisor that dies leaves its children running.
- Before restarting a supervisor, end what it started: Init has Process end Device's drivers and ApiNative's apps (`IProcessService.EndAllOf`).
- A process that alone holds others' handles (Process) cannot be restarted; its loss restarts the machine.
