// The x64 implementation of each HAL contract (plan §3.1). Compiled only into the x64 kernel.
global using HalCpu = DotKernel.Hal.X64.X64Cpu;
global using HalMmu = DotKernel.Hal.X64.X64Mmu;
global using HalPlatform = DotKernel.Hal.X64.X64Platform;
global using HalTrap = DotKernel.Hal.X64.X64Trap;
global using HalIrq = DotKernel.Hal.X64.X64Irq;
global using HalTimer = DotKernel.Hal.X64.X64Timer;
global using HalContext = DotKernel.Hal.X64.X64Context;
global using HalSmp = DotKernel.Hal.X64.X64Smp;
global using HalSyscall = DotKernel.Hal.X64.X64Syscall;
global using HalIommu = DotKernel.Hal.X64.X64Iommu;
