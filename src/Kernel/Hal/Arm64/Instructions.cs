using System.Runtime;
using System.Runtime.CompilerServices;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    // The arm64 instructions C# cannot express, implemented in Hal/Arm64/Cpu.S and Semihosting.S.
    internal static class Instructions
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read32")]
        public static extern uint MmioRead32(nuint address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write32")]
        public static extern void MmioWrite32(nuint address, uint value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_halt_forever")]
        public static extern void HaltForever();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_psci_hvc")]
        public static extern ulong PsciHvc(ulong function, ulong first, ulong second, ulong third);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_psci_smc")]
        public static extern ulong PsciSmc(ulong function, ulong first, ulong second, ulong third);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_arm64_clear_branches")]
        public static extern void ClearBranches(ulong call);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_cpu_restart_address")]
        public static extern ulong CpuRestartAddress();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_cpu_restarted_address")]
        public static extern ulong CpuRestartedAddress();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_hcr_el2")]
        public static extern ulong ReadHcrEl2();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_semihosting_exit")]
        public static extern void SemihostingExit(uint status);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_midr")]
        public static extern ulong ReadMidr();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_ctr")]
        public static extern ulong ReadCtr();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_dcache_clean")]
        public static extern void CleanDataCacheLine(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_dcache_clean_invalidate")]
        public static extern void CleanInvalidateDataCacheLine(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_dcache_clean_pou")]
        public static extern void CleanDataCacheLineToUnification(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_icache_synchronise")]
        public static extern void SynchroniseInstructionCaches();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_dsb_sy")]
        public static extern void DataSynchronizationBarrierSystem();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_id_aa64pfr0")]
        public static extern ulong ReadIdAa64Pfr0();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_id_aa64pfr1")]
        public static extern ulong ReadIdAa64Pfr1();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_id_aa64isar0")]
        public static extern ulong ReadIdAa64Isar0();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_arm64_start_signing")]
        public static extern void StartSigning(ulong keyLow, ulong keyHigh, void* next, void* first, void* second);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_arm64_strip")]
        public static extern ulong StripSignature(ulong returnAddress);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_id_aa64isar2")]
        public static extern ulong ReadIdAa64Isar2();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_id_aa64isar1")]
        public static extern ulong ReadIdAa64Isar1();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_id_aa64mmfr1")]
        public static extern ulong ReadIdAa64Mmfr1();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_sctlr")]
        public static extern ulong ReadSctlr();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_sctlr")]
        public static extern void WriteSctlr(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_enable_pan")]
        public static extern void EnablePan();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_tlb_invalidate_all")]
        public static extern void TlbInvalidateAll();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_set_vector_base")]
        public static extern void SetVectorBase();

        /// <summary>Writes MDSCR_EL1 (#194), with the OS Lock open, which a reset closes and which keeps the CPU from stepping.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_arm64_set_stepping")]
        public static extern void SetStepping(ulong debugControl);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_invalid_instruction")]
        public static extern void InvalidInstruction();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_frame_pointer")]
        public static extern ulong ReadFramePointer();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_ttbr1")]
        public static extern ulong ReadTtbr1();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_tcr")]
        public static extern ulong ReadTcr();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_switch_page_tables")]
        public static extern void SwitchPageTables(ulong root);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_invalidate_page")]
        public static extern void InvalidatePage(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_mair")]
        public static extern ulong ReadMair();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_mair")]
        public static extern void WriteMair(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_rndr")]
        public static extern int ReadRndr(ulong* value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_cntvct")]
        public static extern ulong ReadVirtualCounter();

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
        [RuntimeImport("dk_invalidate_page_everywhere")]
        public static extern void InvalidatePageEverywhere(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_tcr")]
        public static extern void WriteTcr(ulong value);

        [RuntimeImport("dk_read_id_aa64mmfr0")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern ulong ReadIdAa64Mmfr0();

        [RuntimeImport("dk_tlbi_asid")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void InvalidateAsid(ulong asidField);

        [RuntimeImport("dk_tlbi_asid_everywhere")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void InvalidateAsidEverywhere(ulong asidField);

        [RuntimeImport("dk_read_tpidr_el0")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern ulong ReadTpidrEl0();

        [RuntimeImport("dk_write_tpidr_el0")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void WriteTpidrEl0(ulong value);

        [RuntimeImport("dk_arm64_enter_user")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void EnterUser(Arm64TrapFrame* frame, ulong destination);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_ttbr0")]
        public static extern ulong ReadTtbr0();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_ttbr0")]
        public static extern void WriteTtbr0(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_gic_send_sgi1")]
        public static extern void GicSendGroup1Sgi(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_dsb")]
        public static extern void DataSynchronizationBarrier();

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
        [RuntimeImport("dk_read_current_el")]
        public static extern uint ReadCurrentExceptionLevel();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_mpidr")]
        public static extern ulong ReadMpidr();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_gic_enable_system_registers")]
        public static extern void GicEnableSystemRegisters();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_gic_write_pmr")]
        public static extern void GicWritePriorityMask(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_gic_write_bpr1")]
        public static extern void GicWriteBinaryPoint1(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_gic_write_igrpen1")]
        public static extern void GicWriteGroup1Enable(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_gic_read_iar1")]
        public static extern ulong GicReadAcknowledge1();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_gic_write_eoir1")]
        public static extern void GicWriteEndOfInterrupt1(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_cntfrq")]
        public static extern ulong ReadCounterFrequency();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_cntv_ctl")]
        public static extern void WriteVirtualTimerControl(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_cntv_cval")]
        public static extern void WriteVirtualTimerCompare(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read8")]
        public static extern byte MmioRead8(nuint address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write8")]
        public static extern void MmioWrite8(nuint address, byte value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read16")]
        public static extern ushort MmioRead16(nuint address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write16")]
        public static extern void MmioWrite16(nuint address, ushort value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read64")]
        public static extern ulong MmioRead64(nuint address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write64")]
        public static extern void MmioWrite64(nuint address, ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_first")]
        public static extern ulong MmioFirst();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_end")]
        public static extern ulong MmioEnd();
    }
}
