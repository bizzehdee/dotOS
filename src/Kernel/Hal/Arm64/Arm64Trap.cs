using System.Runtime.CompilerServices;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Hal.Arm64
{
    internal sealed unsafe class Arm64Trap : IHalTrap
    {
        // ESR_ELx fields (Arm ARM D24.2.40).
        private const int ExceptionClassShift = 26;
        private const ulong ExceptionClassMask = 0x3F;
        private const ulong FaultStatusMask = 0x3F;
        private const ulong DataAbortWrite = 1UL << 6;          // WnR
        private const ulong FarNotValid = 1UL << 10;            // FnV

        private const ulong ClassUnknown = 0x00;
        private const ulong ClassInstructionAbortLower = 0x20;
        private const ulong ClassInstructionAbortSame = 0x21;
        private const ulong ClassDataAbortLower = 0x24;
        private const ulong ClassDataAbortSame = 0x25;
        private const ulong ClassStepLower = 0x32;
        private const ulong ClassBrk = 0x3C;
        private const ulong ClassSvc64 = 0x15;
        private const ulong InstructionBytes = 4;

        // DFSC/IFSC with the level bits (1:0) cleared.
        private const ulong StatusTranslationFault = 0b0001_00;
        private const ulong StatusPermissionFault = 0b0011_00;

        private const int GeneralRegisterCount = 31;
        private const int ReportedRegisterCount = 36;
        private const int FramePointer = 29;
        private const int LinkRegister = 30;

        // An AAPCS64 frame record: the caller's x29, then the return address. 16-byte aligned.
        private const ulong FrameRecordSize = 16;

        // What backtraces need, kept by Initialise.
        private static ulong s_stackLow;
        private static ulong s_stackHigh;
        private static delegate*<ulong, StackRange> s_stackContaining;
        private static ulong s_textStart;
        private static ulong s_textEnd;

        private Arm64Trap()
        {
        }

        public static void Initialise(ImageLayout* layout, Requests* requests, delegate*<ulong, StackRange> stackContaining)
        {
            s_stackContaining = stackContaining;
            s_textStart = layout->TextStart;
            s_textEnd = layout->TextEnd;
            Instructions.SetVectorBase();
        }

        public static int TrapStacksPerCpu => 0;

        // Another CPU (#24): the vector table every CPU shares.
        public static void InitialiseCpu(CpuLocal* local, ulong* trapStackTops) => Instructions.SetVectorBase();

        // SPSR.M[3:2] is the exception level the trap came from: 0 is EL0.
        public static bool FromUser(TrapFrame* frame) => (((Arm64TrapFrame*)frame)->Spsr & 0xC) == 0;

        // The stubs have no frame, so returning from one takes only the return address.
        public static bool TryLeaveDeviceAccess(TrapFrame* frame)
        {
            var f = (Arm64TrapFrame*)frame;
            if (f->Elr < Instructions.MmioFirst() || f->Elr >= Instructions.MmioEnd())
                return false;
            f->Elr = f->X[30];
            return true;
        }

        public static TrapInfo Decode(TrapFrame* trapFrame)
        {
            var frame = (Arm64TrapFrame*)trapFrame;
            var esr = frame->Esr;
            var exceptionClass = (esr >> ExceptionClassShift) & ExceptionClassMask;
            var name = ClassName(exceptionClass, frame->Vector);

            // ESR and FAR are written only by synchronous exceptions: for an IRQ they still describe whatever
            // exception came before (on a CPU Limine started, one from before the kernel ran).
            var synchronous = IsSynchronous(frame->Vector);
            var isInstructionAbort = synchronous && exceptionClass is ClassInstructionAbortLower or ClassInstructionAbortSame;
            var isDataAbort = synchronous && exceptionClass is ClassDataAbortLower or ClassDataAbortSame;
            if (isInstructionAbort || isDataAbort)
            {
                var access = isInstructionAbort ? MemoryAccess.Execute
                    : (esr & DataAbortWrite) != 0 ? MemoryAccess.Write
                    : MemoryAccess.Read;
                var status = (esr & FaultStatusMask) & ~0b11UL;
                var reason = status == StatusTranslationFault ? FaultReason.NotMapped
                    : status == StatusPermissionFault ? FaultReason.Permission
                    : FaultReason.Other;
                var hasAddress = (esr & FarNotValid) == 0;
                return new TrapInfo(name, "ESR", esr, frame->Elr, access, reason, hasAddress, frame->Far);
            }

            // Only synchronous exceptions carry a meaningful ESR; IRQ, FIQ and SError keep their name.
            var kind = IsIrq(frame->Vector) ? TrapKind.Interrupt
                : !synchronous ? TrapKind.Other
                : exceptionClass == ClassUnknown ? TrapKind.InvalidInstruction
                : exceptionClass == ClassBrk ? TrapKind.Breakpoint
                : exceptionClass == ClassStepLower ? TrapKind.Step
                : exceptionClass == ClassSvc64 && FromUser(trapFrame) ? TrapKind.Syscall
                : TrapKind.Other;
            return new TrapInfo(kind, name, "ESR", esr, frame->Elr);
        }

        // ELR holds the brk itself.
        public static void ResumePastBreakpoint(TrapFrame* frame) => ((Arm64TrapFrame*)frame)->Elr += InstructionBytes;

        public static void RestartBreakpoint(TrapFrame* frame)
        {
        }

        // Arm ARM D2.11 (#194): with MDSCR_EL1.SS set, a return with SPSR.SS set runs one instruction, and one with it clear none. The CPU
        // clears it once the instruction has run, so after an interrupt it says which of the two is left.
        private const ulong StepInstruction = 1UL << 21;
        private const ulong StepEnable = 1;

        public static bool CanStep => true;

        public static void BeginStep(TrapFrame* trapFrame, bool first)
        {
            if (first)
                ((Arm64TrapFrame*)trapFrame)->Spsr |= StepInstruction;
            Instructions.SetStepping(StepEnable);
        }

        public static void PauseStep(TrapFrame* trapFrame, bool ended)
        {
            Instructions.SetStepping(0);
            if (ended)
                ((Arm64TrapFrame*)trapFrame)->Spsr &= ~StepInstruction;
        }

        // PSTATE's N, Z, C and V: what user code may change (#41). The mode, mask and other bits stay.
        private const ulong ConditionFlags = 0xF000_0000;

        public static void ReadUserRegisters(TrapFrame* trapFrame, ulong threadPointer, DotOS.Abi.ThreadRegisters* state)
        {
            var frame = (Arm64TrapFrame*)trapFrame;
            *state = default;
            for (var i = 0; i < 31; i++)
                state->General[i] = frame->X[i];
            state->ProgramCounter = frame->Elr;
            state->StackPointer = frame->Sp;
            state->Flags = frame->Spsr & ConditionFlags;
            state->ThreadPointer = threadPointer;
        }

        public static ulong WriteUserRegisters(TrapFrame* trapFrame, DotOS.Abi.ThreadRegisters* state)
        {
            var frame = (Arm64TrapFrame*)trapFrame;
            for (var i = 0; i < 31; i++)
                frame->X[i] = state->General[i];
            frame->Elr = state->ProgramCounter;
            frame->Sp = state->StackPointer;
            frame->Spsr = (frame->Spsr & ~ConditionFlags) | (state->Flags & ConditionFlags);
            return state->ThreadPointer;
        }

        public static int RegisterCount => ReportedRegisterCount;

        public static string RegisterName(int index) => index switch
        {
            0 => "x0", 1 => "x1", 2 => "x2", 3 => "x3", 4 => "x4", 5 => "x5", 6 => "x6", 7 => "x7",
            8 => "x8", 9 => "x9", 10 => "x10", 11 => "x11", 12 => "x12", 13 => "x13", 14 => "x14",
            15 => "x15", 16 => "x16", 17 => "x17", 18 => "x18", 19 => "x19", 20 => "x20", 21 => "x21",
            22 => "x22", 23 => "x23", 24 => "x24", 25 => "x25", 26 => "x26", 27 => "x27", 28 => "x28",
            29 => "x29", 30 => "x30",
            31 => "sp",
            32 => "pc",
            33 => "pstate",
            34 => "esr",
            35 => "far",
            _ => "?",
        };

        public static ulong RegisterValue(TrapFrame* trapFrame, int index)
        {
            var frame = (Arm64TrapFrame*)trapFrame;
            if (index >= 0 && index < GeneralRegisterCount)
                return frame->X[index];
            return index switch
            {
                31 => frame->Sp,
                32 => frame->Elr,
                33 => frame->Spsr,
                34 => frame->Esr,
                35 => frame->Far,
                _ => 0,
            };
        }

        public static int Backtrace(TrapFrame* trapFrame, ulong* programCounters, int capacity)
        {
            var frame = (Arm64TrapFrame*)trapFrame;
            if (capacity <= 0)
                return 0;
            var count = 0;
            programCounters[count++] = frame->Elr;

            // A trap outside the kernel's code (a call through a bad pointer, a branch to data) was
            // reached by a call that built no frame record yet: its return address is still in x30.
            var lr = frame->X[LinkRegister];
            if ((frame->Elr < s_textStart || frame->Elr >= s_textEnd) && lr != 0 && count < capacity)
                programCounters[count++] = Instructions.StripSignature(lr);

            return WalkFrameRecords(frame->X[FramePointer], programCounters, count, capacity);
        }

        // Not inlined, so x29 is this method's own frame record and the first return address is the
        // one into the caller.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int BacktraceFromHere(ulong* programCounters, int capacity) =>
            WalkFrameRecords(Instructions.ReadFramePointer(), programCounters, 0, capacity);

        // Follows the x29 chain. Each record must be 16-byte aligned, inside the stack it starts on, and above
        // the one before it, so a corrupt chain ends the walk instead of faulting or looping. A frameless
        // leaf function builds no record, so its caller is not listed.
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
                if (framePointer == 0 || (framePointer & (FrameRecordSize - 1)) != 0)
                    break;
                if (framePointer < s_stackLow || framePointer > s_stackHigh - FrameRecordSize || framePointer <= previous)
                    break;

                var record = (ulong*)framePointer;
                var returnAddress = record[1];
                if (returnAddress == 0)
                    break;
                programCounters[count++] = Instructions.StripSignature(returnAddress);
                previous = framePointer;
                framePointer = record[0];
            }

            return count;
        }

        // The vector table's entries go synchronous, IRQ, FIQ, SError within each group of four.
        private static bool IsSynchronous(ulong vector) => (vector & 3) == 0;

        private static bool IsIrq(ulong vector) => (vector & 3) == 1;

        // Arm ARM D24.2.40, ESR_ELx.EC.
        private static string ClassName(ulong exceptionClass, ulong vector)
        {
            switch (vector & 3)
            {
                case 1: return "IRQ";
                case 2: return "FIQ";
                case 3: return "SError";
            }

            return exceptionClass switch
            {
                0x00 => "undefined instruction or unknown reason",
                0x01 => "trapped WFI or WFE",
                0x07 => "trapped FP or SIMD access",
                0x0E => "illegal execution state",
                0x15 => "SVC from AArch64",
                0x1C => "pointer authentication failure",
                0x18 => "trapped system register access",
                0x20 => "instruction abort, lower EL",
                0x21 => "instruction abort, same EL",
                0x22 => "PC alignment fault",
                0x24 => "data abort, lower EL",
                0x25 => "data abort, same EL",
                0x26 => "SP alignment fault",
                0x2C => "trapped floating-point exception",
                0x30 => "breakpoint, lower EL",
                0x31 => "breakpoint, same EL",
                0x32 => "software step, lower EL",
                0x33 => "software step, same EL",
                0x34 => "watchpoint, lower EL",
                0x35 => "watchpoint, same EL",
                0x3C => "BRK instruction",
                _ => "synchronous exception",
            };
        }
    }
}
