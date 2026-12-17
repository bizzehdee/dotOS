# ESR and FAR are stale when the exception is an interrupt

Established: 2026-12-17

On arm64, ESR_ELx and FAR_ELx are written only for synchronous exceptions (and SError). An IRQ or FIQ
leaves them holding whatever the last synchronous exception wrote. `Arm64Trap.Decode` used to test ESR's
exception class for an abort before looking at which vector was taken; on the boot CPU ESR happened to hold
something else, but on CPUs Limine started it held an instruction abort from before the kernel ran, so the
first timer IRQ on such a CPU was reported as `memory fault ... cause: IRQ (ESR 0x86000004)` and panicked.

**Evidence:** `-smp 4` boots on 2026-12-17: CPU 1 panicked in `dk_wait_for_interrupt` with a stale ESR and a
FAR in Limine's lower-half memory; with `Decode` reading ESR only for synchronous vectors, every CPU ran.

**Apply:** decode ESR and FAR only for the synchronous vector entries; read before changing
`Arm64Trap.Decode` or reporting fault details for an interrupt.
