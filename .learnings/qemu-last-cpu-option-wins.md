# A later `-cpu` replaces run.sh's

Established: 2026-12-16

QEMU keeps the last `-cpu` option it is given. `run.sh` puts arguments after `--` after its own,
so `run.sh --arch x64 --test -- -cpu Skylake-Client-v4` boots an Intel model although `run.sh`
passes `-cpu max` (which TCG reports as AMD). `-cpu qemu64` boots OVMF, Limine and the kernel even
though it lacks x86-64-v2, which makes the kernel's baseline refusal testable.

**Evidence:** `CpuModelTests` on 2026-12-16: `CPU: Intel` on Skylake-Client-v4, `CPU: AMD` on
EPYC-v4 and on the default, `boot stopped: CPU lacks x86-64-v2` with status 35 on qemu64.

**Apply:** use `--` and `-cpu` to test other CPU models instead of adding options to `run.sh`.
