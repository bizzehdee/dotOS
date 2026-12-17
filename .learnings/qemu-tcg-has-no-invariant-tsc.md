# QEMU's TCG reports no invariant TSC

Established: 2026-12-17

Under TCG, `qemu-system-x86_64 -cpu max` (QEMU 10.2.1) does not set CPUID.80000007H:EDX[8], the
invariant TSC bit. The kernel therefore never uses the TSC as its clock in the x64 tests: it uses the
HPET's 64-bit main counter (`clock: HPET 100.00 MHz`), and with the HPET removed it falls back to the
TSC with `warning: clock: TSC is not invariant`. A test that expects `clock: TSC` without that warning
would need a CPU that reports the bit, which TCG does not give.

The HPET can be removed with `-machine q35,hpet=off` after `run.sh`'s own `-machine q35`: QEMU merges
repeated `-machine` options, unlike `-cpu`, where the last one wins
(`qemu-last-cpu-option-wins.md`).

QEMU's LAPIC timer runs at 1 GHz, so divided by 16 it calibrates to about 62.5 MHz against both the
HPET and the PM timer, a useful check that calibration works.

**Evidence:** boots of the x64 tick scenario on 2026-12-17: `clock: HPET 100.00 MHz` and `timer: LAPIC
62.58 MHz, calibrated against HPET` by default; `clock: TSC 3.40 GHz`, `timer: LAPIC 62.59 MHz,
calibrated against PM timer` and the warning with `-machine q35,hpet=off`.

**Apply:** read before writing a test about the x64 clock, or before changing how `run.sh` picks the
machine or CPU.
