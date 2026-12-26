// The riscv64 implementation of each HAL contract (plan §3.1). Compiled only into the riscv64 kernel.
global using HalCpu = DotKernel.Hal.RiscV64.RiscV64Cpu;
global using HalMmu = DotKernel.Hal.RiscV64.RiscV64Mmu;
global using HalPlatform = DotKernel.Hal.RiscV64.RiscV64Platform;
global using HalTrap = DotKernel.Hal.RiscV64.RiscV64Trap;
global using HalIrq = DotKernel.Hal.RiscV64.RiscV64Irq;
global using HalTimer = DotKernel.Hal.RiscV64.RiscV64Timer;
global using HalContext = DotKernel.Hal.RiscV64.RiscV64Context;
global using HalSmp = DotKernel.Hal.RiscV64.RiscV64Smp;
global using HalSyscall = DotKernel.Hal.RiscV64.RiscV64Syscall;
global using HalIommu = DotKernel.Hal.RiscV64.RiscV64Iommu;
