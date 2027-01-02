# Stepping a program by one instruction: what each architecture needs, and where a step never ends

Established: 2027-01-01 (#194)

- **arm64 does not step while the OS Lock is closed, and a reset closes it.** `MDSCR_EL1.SS` and `SPSR_EL1.SS` are then without effect, and nothing says so.
  Breakpoint instructions work regardless. EL2 can also take debug exceptions for itself (`MDCR_EL2`, unknown after a reset).
- **`SPSR.SS` tells after an interrupt whether the instruction has run.** Set again on the way back, a second one runs. `MDSCR_EL1.SS` is per CPU, so it is on only
  from the return to the program until its next trap.
- **A trap between a load-exclusive and its store makes the store fail, every time.** Stepping through the loop never ends. The same holds for riscv64's `lr` and
  `sc`. The program's compare-and-swap is such a loop on both, so a debugger meets one soon. It has to run as one step, to a breakpoint after the store and to
  one wherever a branch leaves it.
- **x64 programs can set the trap flag themselves, and a stepped `pushf` stores it.** So a debug trap with the flag set may come long after the debugger left.
  Clear the flag and go on; do not treat it as a fault.
- **riscv64 has no step for S-mode.** The next instruction has to be worked out, and `c.ebreak` fits wherever an instruction can be.

**Evidence:** `debug-step` on all three, arm64 also from EL2 with and without VHE; Arm ARM DDI 0487N.a D2.3 and D2.11; Intel SDM vol. 3, "Single-Step Exception
Condition".

**Apply:** to anything that stops a program between two instructions.
