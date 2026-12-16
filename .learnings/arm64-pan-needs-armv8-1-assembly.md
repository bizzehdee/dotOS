# `msr pan` needs `.arch armv8.1-a` with clang

Established: 2026-12-16

PAN is an ARMv8.1 feature. Assembling `msr pan, #1` for `aarch64-unknown-elf` without an
architecture directive fails: `error: expected writable system register or pstate`.
`Hal/Arm64/Cpu.S` wraps `dk_enable_pan` in `.arch armv8.1-a` … `.arch armv8-a`, so only that
function may use v8.1 encodings. The kernel calls it only when `ID_AA64MMFR1_EL1.PAN` is non-zero;
on an ARMv8.0 core such as cortex-a72 the instruction would be undefined.

**Evidence:** clang 21.1.8 on a two-line test file, 2026-12-16; `CpuModelTests` reports
`PAN: enabled` on cortex-a76 and `BootTests` `PAN: absent` on cortex-a72.

**Apply:** wrap any instruction above ARMv8.0 the same way, in its own function, and call it only
behind its ID-register check.
