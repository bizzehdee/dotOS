# What entropy each QEMU test machine offers the kernel

Established: 2026-12-16

Under the run.sh command lines:
- **x64** (`-cpu max`): RDRAND and RDSEED are present.
- **arm64** (`-cpu cortex-a72`, ACPI): no `RNDR` (FEAT_RNG is ARMv8.5), and Limine gives no device
  tree, so only counter jitter is left.
- **riscv64** (`-cpu rv64`, `acpi=off`): no Zkr, but the device tree QEMU builds has
  `/chosen/rng-seed`, and edk2 passes it through to Limine. With `-cpu rv64,zkr=true`, the `seed`
  CSR works from S-mode: OpenSBI grants access.

**Evidence:** the stack cookie's boot line on each machine on 2026-12-16, and a manual run with
`build/run.sh --arch riscv64 --test -- -cpu rv64,zkr=true`, which reported
`stack cookie: Zkr seed, device tree seed, counter jitter`.

**Apply:** expect arm64's weak-cookie warning under QEMU. Test arm64 hardware entropy on a CPU with
FEAT_RNG, and Zkr by adding `zkr=true`.
