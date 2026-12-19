# The kernel's architecture property is KernelArch

Established: 2026-12-19

`src/Kernel/DotKernel.Kernel.csproj` picks its HAL from `KernelArch` (default `x64`). Any other property name is ignored
without a warning, so `dotnet build src/Kernel -p:DkArch=arm64` compiles the x64 kernel and reports success.

**Evidence:** #54. Compiling with `-p:DkArch=arm64` reported 0 errors, while `build/build.sh --arch arm64` failed on a
duplicate `Instructions.DataSynchronizationBarrier` in the arm64 HAL.

**Apply:** check a single architecture's kernel with `dotnet build src/Kernel -c Release -p:KernelArch=<x64|arm64|riscv64>`,
or with `build/build.sh --arch <arch>`.
