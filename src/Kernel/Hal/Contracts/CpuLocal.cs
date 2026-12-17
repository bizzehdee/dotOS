using System.Runtime.InteropServices;

namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// One CPU's block of per-CPU data (#24), reached through the per-CPU pointer register (x64 GS base,
    /// arm64 <c>TPIDR_EL1</c>, riscv64 <c>tp</c>). The kernel allocates one per CPU and never frees it. The
    /// first fields have fixed offsets because assembly reads them.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct CpuLocal
    {
        /// <summary>Offset 0: the block's own address, so x64 can read it with one <c>mov %gs:0</c>.</summary>
        public CpuLocal* Self;

        /// <summary>Offset 8: the CPU's index, 0 to <c>CpuCount</c> − 1, in the boot loader's order.</summary>
        public ulong Index;

        /// <summary>Offset 16: where the arm64 and riscv64 trap entries go when a kernel stack overflowed.</summary>
        public ulong EmergencyStackTop;

        /// <summary>
        /// Offset 24: the top of the running thread's kernel stack, where a trap or syscall from user mode
        /// builds its frame (riscv64 trap entry, x64 syscall entry; #29). Set by the scheduler on every switch.
        /// </summary>
        public ulong KernelStackTop;

        /// <summary>Offset 32: the user stack pointer, parked by a user-mode entry until its frame exists.</summary>
        public ulong UserStackScratch;

        /// <summary>Offset 40: a register parked by the riscv64 trap entry while it checks the stack.</summary>
        public ulong TrapScratch;

        /// <summary>The LAPIC ID, the MPIDR affinity fields, or the hart ID.</summary>
        public ulong HardwareId;

        /// <summary>IPI reasons waiting for this CPU, one bit each, set atomically before the IPI is sent.</summary>
        public long PendingIpis;

        /// <summary>Set once the CPU runs on the kernel's own stack and page tables.</summary>
        public int Online;

        /// <summary>Set once the CPU translates through the kernel's page tables, so TLB shootdowns include it.</summary>
        public int TablesActive;

        /// <summary>The kernel's: how deep this CPU is in interrupt handling (0 in thread context).</summary>
        public int InterruptDepth;

        /// <summary>The kernel's: set while this CPU handles a trap that is not an interrupt.</summary>
        public int HandlingTrap;

        /// <summary>The kernel's: the scheduler wants this CPU to switch at the end of its interrupt.</summary>
        public int PreemptRequested;

        /// <summary>The kernel's: the running thread's log line buffer, so lines from several CPUs stay whole.</summary>
        public ulong LogLine;

        /// <summary>Per-CPU state the HAL keeps for itself (the GICv3 redistributor frame, the PLIC context).</summary>
        public fixed ulong Hal[4];
    }
}
