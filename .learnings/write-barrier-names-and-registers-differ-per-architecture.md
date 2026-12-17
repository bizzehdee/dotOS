# The write barriers' names and registers differ per architecture

Established: 2026-12-16

ILC 11.0.1 demands these write barriers:

| Architecture | Unchecked | Checked (store through a ref) | Registers |
|---|---|---|---|
| x64 | `RhpAssignRef` | `RhpCheckedAssignRef` | location `rdi`, reference `rsi` (the C ABI) |
| arm64 | `RhpAssignRefArm64` | `RhpCheckedAssignRefArm64` | location `x14` (preserved), reference `x15`; only `x12`, `x17` trashed |
| riscv64 | `RhpAssignRefRiscV64` | `RhpCheckedAssignRef` (no suffix) | location `t3` (preserved), reference `t4`; only `t2`, `t6` trashed |

The arm64 and riscv64 ones cannot be C#: callers keep live values in the other registers.

**Evidence:** the probe's undefined symbols after it gained a store through a `ref` (2026-12-16);
the contracts are in `runtime/<arch>/WriteBarriers.S` at dotnet/runtime v11.0.1
(`https://github.com/dotnet/runtime/tree/v11.0.1/src/coreclr/runtime`).

**Apply:** keep the barriers in `Hal/<Arch>/RuntimeStubs.S`, and keep their release ordering (`stlr`,
`fence rw,rw`) so that another CPU never sees a reference before the object's contents.
