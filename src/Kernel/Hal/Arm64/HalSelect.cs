// The arm64 implementation of each HAL contract (plan §3.1). Compiled only into the arm64 kernel.
global using HalCpu = DotKernel.Hal.Arm64.Arm64Cpu;
global using HalMmu = DotKernel.Hal.Arm64.Arm64Mmu;
global using HalPlatform = DotKernel.Hal.Arm64.Arm64Platform;
global using HalTrap = DotKernel.Hal.Arm64.Arm64Trap;
global using HalIrq = DotKernel.Hal.Arm64.Arm64Irq;
global using HalTimer = DotKernel.Hal.Arm64.Arm64Timer;
global using HalContext = DotKernel.Hal.Arm64.Arm64Context;
global using HalSmp = DotKernel.Hal.Arm64.Arm64Smp;
global using HalSyscall = DotKernel.Hal.Arm64.Arm64Syscall;
global using HalIommu = DotKernel.Hal.Arm64.Arm64Iommu;
