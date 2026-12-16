using DotKernel.Hal.Contracts;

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

        // DFSC/IFSC with the level bits (1:0) cleared.
        private const ulong StatusTranslationFault = 0b0001_00;
        private const ulong StatusPermissionFault = 0b0011_00;

        private const int GeneralRegisterCount = 31;
        private const int ReportedRegisterCount = 36;

        private Arm64Trap()
        {
        }

        public static void Initialise() => Instructions.SetVectorBase();

        public static TrapInfo Decode(TrapFrame* trapFrame)
        {
            var frame = (Arm64TrapFrame*)trapFrame;
            var esr = frame->Esr;
            var exceptionClass = (esr >> ExceptionClassShift) & ExceptionClassMask;
            var name = ClassName(exceptionClass, frame->Vector);

            var isInstructionAbort = exceptionClass is ClassInstructionAbortLower or ClassInstructionAbortSame;
            var isDataAbort = exceptionClass is ClassDataAbortLower or ClassDataAbortSame;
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
            var kind = exceptionClass == ClassUnknown && IsSynchronous(frame->Vector)
                ? TrapKind.InvalidInstruction
                : TrapKind.Other;
            return new TrapInfo(kind, name, "ESR", esr, frame->Elr);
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

        // The vector table's entries go synchronous, IRQ, FIQ, SError within each group of four.
        private static bool IsSynchronous(ulong vector) => (vector & 3) == 0;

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
