using System.Runtime;
using System.Runtime.CompilerServices;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    // The x64 instructions C# cannot express, implemented in Hal/X64/Cpu.S and TrapTables.S.
    internal static unsafe class Instructions
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_outb")]
        public static extern void OutByte(ushort port, byte value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_inb")]
        public static extern byte InByte(ushort port);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_halt_forever")]
        public static extern void HaltForever();

        // Hal/X64/TrapEntry.S: trap entries save FP/SIMD state with XSAVE in an area of this size.
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_x64_use_xsave")]
        public static extern void UseXsaveForTraps(ulong areaBytes);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_cpuid")]
        public static extern void Cpuid(uint leaf, uint subleaf, CpuidResult* result);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_cr0")]
        public static extern ulong ReadCr0();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_cr0")]
        public static extern void WriteCr0(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_cr4")]
        public static extern ulong ReadCr4();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_cr4")]
        public static extern void WriteCr4(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_xgetbv")]
        public static extern ulong ReadExtendedControlRegister(uint index);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_xsetbv")]
        public static extern void WriteExtendedControlRegister(uint index, ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_rdmsr")]
        public static extern ulong ReadMsr(uint msr);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_wrmsr")]
        public static extern void WriteMsr(uint msr, ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_load_gdt")]
        public static extern void LoadGdt(void* table, ushort limit, ushort codeSelector, ushort dataSelector);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_load_idt")]
        public static extern void LoadIdt(void* table, ushort limit);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_load_task_register")]
        public static extern void LoadTaskRegister(ushort selector);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_invalid_instruction")]
        public static extern void InvalidInstruction();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_x64_trap_tables")]
        public static extern X64TrapTables* TrapTables();

        // Stores the caller's callee-saved registers, rsp and return address at their DWARF numbers.
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_capture_registers")]
        public static extern void CaptureRegisters(ulong* values);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_cr3")]
        public static extern ulong ReadCr3();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_switch_page_tables")]
        public static extern void SwitchPageTables(ulong root);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_cr3")]
        public static extern void WriteCr3(ulong value);

        [RuntimeImport("dk_invpcid_single")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void InvalidatePcid(ulong pcid);

        [RuntimeImport("dk_invpcid_all")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void InvalidateAllPcids();

        [RuntimeImport("dk_x64_write_speculation_on_entry")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void WriteSpeculationOnEntry(uint value);

        [RuntimeImport("dk_x64_separate_programs")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void SeparatePrograms(bool hasBarrier);

        [RuntimeImport("dk_read_fs_base")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern ulong ReadFsBase();

        [RuntimeImport("dk_write_fs_base")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void WriteFsBase(ulong value);

        [RuntimeImport("dk_x64_use_smap")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void UseSmapForTraps();

        [RuntimeImport("dk_x64_syscall_entry_address")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern ulong SyscallEntryAddress();

        [RuntimeImport("dk_x64_enter_user")]
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void EnterUser(X64TrapFrame* frame, ulong destination);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_invalidate_page")]
        public static extern void InvalidatePage(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_rdseed")]
        public static extern int ReadRdseed(ulong* value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_rdrand")]
        public static extern int ReadRdrand(ulong* value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_rdtsc")]
        public static extern ulong ReadTimeStampCounter();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_interrupts_enable")]
        public static extern void EnableInterrupts();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_interrupts_disable")]
        public static extern void DisableInterrupts();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_cpu_restart_code")]
        public static extern ulong CpuRestartCode();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_cpu_restart_long_mode")]
        public static extern ulong CpuRestartLongMode();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_cpu_restarted_address")]
        public static extern ulong CpuRestartedAddress();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_sleep")]
        public static extern void Sleep(ulong* stackTop);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_context_resume_address")]
        public static extern ulong ContextResumeAddress();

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
        [RuntimeImport("dk_context_switch")]
        public static extern void ContextSwitch(ulong* saveStackPointer, ulong next);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_context_prepare")]
        public static extern ulong ContextPrepare(ulong stackTop);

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
        [RuntimeImport("dk_wait_by_mwait")]
        public static extern void WaitByMwait(uint hint);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read32")]
        public static extern uint MmioRead32(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write32")]
        public static extern void MmioWrite32(ulong address, uint value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read64")]
        public static extern ulong MmioRead64(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_inl")]
        public static extern uint InDword(ushort port);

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
        [RuntimeImport("dk_mmio_write64")]
        public static extern void MmioWrite64(ulong address, ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_flush_cache_line")]
        public static extern void FlushCacheLine(ulong address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_first")]
        public static extern ulong MmioFirst();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_end")]
        public static extern ulong MmioEnd();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_inw")]
        public static extern ushort InWord(ushort port);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_outw")]
        public static extern void OutWord(ushort port, ushort value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_outl")]
        public static extern void OutDword(ushort port, uint value);
    }
}
