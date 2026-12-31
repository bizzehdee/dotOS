# Turning PAC on breaks every function that is already on the stack

Established: 2026-12-31 (#105)

`paciasp` and `autiasp` do nothing while `SCTLR_EL1.EnIA` is 0. A function that began before EnIA was set, or under another key,
has saved an address without the right signature, and its `autiasp` spoils it on the way out. So the switch cannot be a call that
comes back: `dk_arm64_start_signing` calls the rest of `kmain`, which never returns, and other CPUs switch in their entry stub.
A new thread's first frame needs its trampoline signed too, with the stack pointer that the switch will have when it returns.

ILC signs with `--codegenopt:JitPacEnabled=1` (11.0.1), in every function that saves x30. It writes no `DW_CFA_AARCH64_negate_ra_state`,
so GDB takes a signed address for the real one. There is no such option for BTI.

**Evidence:** `llvm-objdump` of the kernel compiled with the option has 1211 `paciasp`; `SignedReturnTests` on neoverse-v1 (a poisoned address
faults) and cortex-a710 (`autiasp` itself traps, FEAT_FPAC).

**Apply:** assembly that saves x30 uses `SIGN_RETURN` and `CHECK_RETURN`. Whatever reads a return address from a stack strips it
(`Instructions.StripSignature`). Test with `-cpu neoverse-v1`: the default cortex-a72 has no PAC and hides a mistake.
