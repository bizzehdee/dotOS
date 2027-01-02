using System.Runtime.CompilerServices;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Hal.RiscV64
{
    internal sealed unsafe class RiscV64Trap : IHalTrap
    {
        // scause (privileged spec, "Supervisor Cause Register"): the top bit marks an interrupt.
        private const ulong CauseInterrupt = 1UL << 63;
        private const ulong CauseCodeMask = ~CauseInterrupt;
        private const ulong EnvironmentCallFromUser = 8;

        private const ulong InstructionMisaligned = 0;
        private const ulong InstructionAccessFault = 1;
        private const ulong IllegalInstruction = 2;
        private const ulong Breakpoint = 3;
        private const ulong LoadMisaligned = 4;
        private const ulong LoadAccessFault = 5;
        private const ulong StoreMisaligned = 6;
        private const ulong StoreAccessFault = 7;
        private const ulong EnvironmentCallUser = 8;
        private const ulong EnvironmentCallSupervisor = 9;
        private const ulong InstructionPageFault = 12;
        private const ulong LoadPageFault = 13;
        private const ulong StorePageFault = 15;
        private const ulong SoftwareCheck = 18;
        private const ulong HardwareError = 19;

        private const int GeneralRegisterCount = 31;     // x1-x31
        private const int ReportedRegisterCount = 35;
        private const int ReturnAddress = 1;             // x1, ra
        private const int FramePointer = 8;              // x8, s0

        // RyuJIT's riscv64 frame record: s0 points at { caller's s0, return address }, 8-byte aligned.
        private const ulong FrameRecordSize = 16;
        private const ulong FrameRecordAlignment = 8;

        // What decoding and backtraces need, kept by Initialise.
        private static ulong s_stackLow;
        private static ulong s_stackHigh;
        private static delegate*<ulong, StackRange> s_stackContaining;
        private static ulong s_textStart;
        private static ulong s_textEnd;
        private static ulong s_directMapOffset;
        private static bool s_hasDirectMap;

        private RiscV64Trap()
        {
        }

        public static void Initialise(ImageLayout* layout, Requests* requests, delegate*<ulong, StackRange> stackContaining)
        {
            s_stackContaining = stackContaining;
            s_textStart = layout->TextStart;
            s_textEnd = layout->TextEnd;
            var hhdm = requests->Hhdm.Response;
            s_hasDirectMap = hhdm != null;
            s_directMapOffset = s_hasDirectMap ? hhdm->Offset : 0;
            Instructions.SetTrapVector();
        }

        public static int TrapStacksPerCpu => 0;

        // Another CPU (#24): the vector table every CPU shares.
        public static void InitialiseCpu(CpuLocal* local, ulong* trapStackTops) => Instructions.SetTrapVector();

        // sstatus.SPP: the privilege the trap came from, 0 for U-mode.
        public static bool FromUser(TrapFrame* frame) => (((RiscV64TrapFrame*)frame)->Sstatus & (1UL << 8)) == 0;

        // The stubs have no frame, so returning from one takes only the return address.
        public static bool TryLeaveDeviceAccess(TrapFrame* frame)
        {
            var f = (RiscV64TrapFrame*)frame;
            if (f->Sepc < Instructions.MmioFirst() || f->Sepc >= Instructions.MmioEnd())
                return false;
            f->Sepc = f->X[1];
            return true;
        }

        public static TrapInfo Decode(TrapFrame* trapFrame)
        {
            var frame = (RiscV64TrapFrame*)trapFrame;
            var cause = frame->Scause;
            var code = cause & CauseCodeMask;
            if ((cause & CauseInterrupt) != 0)
                return new TrapInfo(TrapKind.Interrupt, InterruptName(code), "scause", cause, frame->Sepc);

            var isExecute = code is InstructionMisaligned or InstructionAccessFault or InstructionPageFault;
            var isRead = code is LoadMisaligned or LoadAccessFault or LoadPageFault;
            var isWrite = code is StoreMisaligned or StoreAccessFault or StorePageFault;
            if (isExecute || isRead || isWrite)
            {
                var access = isExecute ? MemoryAccess.Execute : isRead ? MemoryAccess.Read : MemoryAccess.Write;
                var reason = code is InstructionPageFault or LoadPageFault or StorePageFault
                    ? PageFaultReason(frame->Stval)
                    : FaultReason.Other;
                return new TrapInfo(ExceptionName(code), "scause", cause, frame->Sepc, access, reason, true, frame->Stval);
            }

            var kind = code switch
            {
                IllegalInstruction => TrapKind.InvalidInstruction,
                Breakpoint => TrapKind.Breakpoint,
                EnvironmentCallFromUser => TrapKind.Syscall,
                _ => TrapKind.Other,
            };
            return new TrapInfo(kind, ExceptionName(code), "scause", cause, frame->Sepc);
        }

        // sepc holds the ebreak itself, which is c.ebreak (2 bytes) when the compressed extension made it
        // so. An instruction is 4 bytes exactly when its two lowest bits are both set (unprivileged spec,
        // "Base Instruction-Length Encoding").
        public static void ResumePastBreakpoint(TrapFrame* trapFrame)
        {
            var frame = (RiscV64TrapFrame*)trapFrame;
            var low = *(ushort*)frame->Sepc;
            frame->Sepc += (low & 0b11) == 0b11 ? 4UL : 2UL;
        }

        public static void RestartBreakpoint(TrapFrame* frame)
        {
        }

        // The S-mode specification has no way to step; a debugger sets a breakpoint on the next instruction instead (#194).
        public static bool CanStep => false;

        public static void BeginStep(TrapFrame* frame, bool first)
        {
        }

        public static void PauseStep(TrapFrame* frame, bool ended)
        {
        }

        private const int StackPointerRegister = 2;
        private const int ThreadPointerRegister = 4;

        // x2 is sp and x4 is tp, both in the frame: StackPointer and ThreadPointer mirror them, and win when written (#41).
        public static void ReadUserRegisters(TrapFrame* trapFrame, ulong threadPointer, DotOS.Abi.ThreadRegisters* state)
        {
            var frame = (RiscV64TrapFrame*)trapFrame;
            *state = default;
            for (var i = 1; i < 32; i++)
                state->General[i] = frame->X[i];
            state->ProgramCounter = frame->Sepc;
            state->StackPointer = frame->X[StackPointerRegister];
            state->ThreadPointer = frame->X[ThreadPointerRegister];
        }

        public static ulong WriteUserRegisters(TrapFrame* trapFrame, DotOS.Abi.ThreadRegisters* state)
        {
            var frame = (RiscV64TrapFrame*)trapFrame;
            for (var i = 1; i < 32; i++)
                frame->X[i] = state->General[i];
            frame->X[StackPointerRegister] = state->StackPointer;
            frame->X[ThreadPointerRegister] = state->ThreadPointer;
            frame->Sepc = state->ProgramCounter;
            return state->ThreadPointer;
        }

        public static int RegisterCount => ReportedRegisterCount;

        // ABI names for x1-x31, then the CSRs the entry saved.
        public static string RegisterName(int index) => index switch
        {
            0 => "ra", 1 => "sp", 2 => "gp", 3 => "tp", 4 => "t0", 5 => "t1", 6 => "t2", 7 => "s0",
            8 => "s1", 9 => "a0", 10 => "a1", 11 => "a2", 12 => "a3", 13 => "a4", 14 => "a5", 15 => "a6",
            16 => "a7", 17 => "s2", 18 => "s3", 19 => "s4", 20 => "s5", 21 => "s6", 22 => "s7", 23 => "s8",
            24 => "s9", 25 => "s10", 26 => "s11", 27 => "t3", 28 => "t4", 29 => "t5", 30 => "t6",
            31 => "pc",
            32 => "sstatus",
            33 => "scause",
            34 => "stval",
            _ => "?",
        };

        public static ulong RegisterValue(TrapFrame* trapFrame, int index)
        {
            var frame = (RiscV64TrapFrame*)trapFrame;
            if (index >= 0 && index < GeneralRegisterCount)
                return frame->X[index + 1];
            return index switch
            {
                31 => frame->Sepc,
                32 => frame->Sstatus,
                33 => frame->Scause,
                34 => frame->Stval,
                _ => 0,
            };
        }

        public static int Backtrace(TrapFrame* trapFrame, ulong* programCounters, int capacity)
        {
            var frame = (RiscV64TrapFrame*)trapFrame;
            if (capacity <= 0)
                return 0;
            var count = 0;
            programCounters[count++] = frame->Sepc;

            // A trap outside the kernel's code (a call through a bad pointer, a jump to data) was
            // reached by a call that built no frame record yet: its return address is still in ra.
            var returnAddress = frame->X[ReturnAddress];
            if ((frame->Sepc < s_textStart || frame->Sepc >= s_textEnd) && returnAddress != 0 && count < capacity)
                programCounters[count++] = returnAddress;

            return WalkFrameRecords(frame->X[FramePointer], programCounters, count, capacity);
        }

        // Not inlined, so s0 is this method's own frame record and the first return address is the
        // one into the caller.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int BacktraceFromHere(ulong* programCounters, int capacity) =>
            WalkFrameRecords(Instructions.ReadFramePointer(), programCounters, 0, capacity);

        // Follows the s0 chain. Each record must be 8-byte aligned, inside the stack it starts on, and above the
        // one before it, so a corrupt chain ends the walk instead of faulting or looping. A leaf function
        // builds no record, so its caller is not listed; ra is in the register dump.
        // A walk reads only the stack it starts on: the boot stack, a thread's or the emergency stack, as the
        // kernel's lookup says. An address on none leaves nothing readable, so the walk stops at once.
        private static void SelectStack(ulong address)
        {
            var range = s_stackContaining(address);
            s_stackLow = range.Low;
            s_stackHigh = range.High;
        }

        private static int WalkFrameRecords(ulong framePointer, ulong* programCounters, int count, int capacity)
        {
            SelectStack(framePointer);
            ulong previous = 0;
            while (count < capacity)
            {
                if (framePointer == 0 || (framePointer & (FrameRecordAlignment - 1)) != 0)
                    break;
                if (framePointer < s_stackLow || framePointer > s_stackHigh - FrameRecordSize || framePointer <= previous)
                    break;

                var record = (ulong*)framePointer;
                var returnAddress = record[1];
                if (returnAddress == 0)
                    break;
                programCounters[count++] = returnAddress;
                previous = framePointer;
                framePointer = record[0];
            }

            return count;
        }

        // RISC-V reports a page fault the same way whether the page is missing or the access is not
        // allowed; the page tables tell them apart.
        private static FaultReason PageFaultReason(ulong address)
        {
            if (!s_hasDirectMap)
                return FaultReason.Other;
            return SvPageTable.TryFindLeaf(Instructions.SatpRead(), address, s_directMapOffset, out _)
                ? FaultReason.Permission
                : FaultReason.NotMapped;
        }

        private static string ExceptionName(ulong code) => code switch
        {
            InstructionMisaligned => "instruction address misaligned",
            InstructionAccessFault => "instruction access fault",
            IllegalInstruction => "illegal instruction",
            Breakpoint => "breakpoint",
            LoadMisaligned => "load address misaligned",
            LoadAccessFault => "load access fault",
            StoreMisaligned => "store/AMO address misaligned",
            StoreAccessFault => "store/AMO access fault",
            EnvironmentCallUser => "environment call from U-mode",
            EnvironmentCallSupervisor => "environment call from S-mode",
            InstructionPageFault => "instruction page fault",
            LoadPageFault => "load page fault",
            StorePageFault => "store/AMO page fault",
            SoftwareCheck => "software check",
            HardwareError => "hardware error",
            _ => "reserved or custom exception",
        };

        private static string InterruptName(ulong code) => code switch
        {
            1 => "supervisor software interrupt",
            5 => "supervisor timer interrupt",
            9 => "supervisor external interrupt",
            13 => "counter-overflow interrupt",
            _ => "reserved or platform interrupt",
        };
    }
}
