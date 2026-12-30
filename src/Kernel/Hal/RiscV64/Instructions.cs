using System.Runtime;
using System.Runtime.CompilerServices;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.RiscV64
{
    // The riscv64 instructions C# cannot express, implemented in Hal/RiscV64/Cpu.S and Semihosting.S.
    internal static unsafe class Instructions
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sstatus_set")]
        public static extern void SstatusSet(ulong bits);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sstatus_clear")]
        public static extern void SstatusClear(ulong bits);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sstatus_read")]
        public static extern ulong SstatusRead();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_satp_write")]
        public static extern void SatpWrite(ulong value);

        [RuntimeImport("dk_fence_all")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void FenceAll();

        [RuntimeImport("dk_fence_asid")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void FenceAsid(ulong asid);

        [RuntimeImport("dk_riscv64_enter_user")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void EnterUser(RiscV64TrapFrame* frame, ulong destination);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_satp_read")]
        public static extern ulong SatpRead();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_set_trap_vector")]
        public static extern void SetTrapVector();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sbi_call")]
        public static extern long SbiCall(ulong extension, ulong function, ulong argument0, ulong argument1, ulong* value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sbi_start_hart")]
        public static extern long SbiStartHart(ulong extension, ulong hartId, ulong entry, ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_hart_restart_address")]
        public static extern ulong HartRestartAddress();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_hart_restarted_address")]
        public static extern ulong HartRestartedAddress();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_invalid_instruction")]
        public static extern void InvalidInstruction();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_frame_pointer")]
        public static extern ulong ReadFramePointer();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_halt_forever")]
        public static extern void HaltForever();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_semihosting_exit")]
        public static extern void SemihostingExit(uint status);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_switch_page_tables")]
        public static extern void SwitchPageTables(ulong satp);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_invalidate_page")]
        public static extern void InvalidatePage(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_seed")]
        public static extern ulong ReadSeed();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_time")]
        public static extern ulong ReadTime();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_interrupts_enable")]
        public static extern void EnableInterrupts();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_interrupts_disable")]
        public static extern void DisableInterrupts();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_ap_entry_address")]
        public static extern ulong ApEntryAddress();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_set_cpu_local")]
        public static extern void SetCpuLocal(CpuLocal* local);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_cpu_local")]
        public static extern CpuLocal* ReadCpuLocal();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sip_clear")]
        public static extern void ClearInterruptPending(ulong bits);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_fence_i")]
        public static extern void FenceInstructions();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_fence_io")]
        public static extern void FenceIo();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_context_switch")]
        public static extern void ContextSwitch(ulong* saveStackPointer, ulong next);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_context_prepare")]
        public static extern ulong ContextPrepare(ulong stackTop);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_kernel_stack_shift")]
        public static extern int KernelStackShift();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_interrupts_save_disable")]
        public static extern uint SaveAndDisableInterrupts();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_interrupts_enabled")]
        public static extern uint InterruptsEnabled();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_spin_wait_hint")]
        public static extern void SpinWaitHint();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_wait_for_interrupt")]
        public static extern void WaitForInterrupt();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sie_set")]
        public static extern void SetInterruptEnable(ulong bits);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sie_clear")]
        public static extern void ClearInterruptEnable(ulong bits);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_stimecmp")]
        public static extern void WriteTimerCompare(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_imsic_write")]
        public static extern void ImsicWrite(ulong select, ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_imsic_set_bits")]
        public static extern void ImsicSetBits(ulong select, ulong bits);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_imsic_clear_bits")]
        public static extern void ImsicClearBits(ulong select, ulong bits);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_imsic_claim")]
        public static extern ulong ImsicClaim();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read32")]
        public static extern uint MmioRead32(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write32")]
        public static extern void MmioWrite32(ulong address, uint value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read8")]
        public static extern byte MmioRead8(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write8")]
        public static extern void MmioWrite8(ulong address, byte value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read16")]
        public static extern ushort MmioRead16(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write16")]
        public static extern void MmioWrite16(ulong address, ushort value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read64")]
        public static extern ulong MmioRead64(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write64")]
        public static extern void MmioWrite64(ulong address, ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_first")]
        public static extern ulong MmioFirst();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_end")]
        public static extern ulong MmioEnd();
    }
}
