using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    internal sealed unsafe class X64Trap : IHalTrap
    {
        private const ushort KernelCodeSelector = 0x08;
        private const ushort KernelDataSelector = 0x10;
        private const ushort TssSelector = 0x18;
        private const int GdtEntries = 5;
        private const int ExceptionVectors = 32;
        private const int IdtGates = 256;

        // 64-bit code (L), and data: present, DPL 0, 4 GiB limit (Intel SDM Vol. 3A, 3.4.5).
        private const ulong KernelCodeDescriptor = 0x00AF_9A00_0000_FFFF;
        private const ulong KernelDataDescriptor = 0x00CF_9200_0000_FFFF;

        // Present, DPL 0, 64-bit available TSS.
        private const ulong TssAccess = 0x89;

        // Present, DPL 0, 64-bit interrupt gate: entry clears IF.
        private const byte InterruptGate = 0x8E;

        private const int VectorNmi = 2;
        private const int VectorInvalidOpcode = 6;
        private const int VectorDoubleFault = 8;
        private const int VectorPageFault = 14;
        private const int VectorMachineCheck = 18;

        private const ulong PageFaultPresent = 1UL << 0;
        private const ulong PageFaultWrite = 1UL << 1;
        private const ulong PageFaultInstructionFetch = 1UL << 4;

        private const int ReportedRegisterCount = 22;

        private X64Trap()
        {
        }

        public static void Initialise()
        {
            var tables = Instructions.TrapTables();

            var tss = tables->Tss;
            tss->Ist1 = tables->DoubleFaultStackTop;
            tss->Ist2 = tables->NmiStackTop;
            tss->Ist3 = tables->MachineCheckStackTop;
            tss->IoMapBase = (ushort)sizeof(TaskStateSegment);   // no I/O permission bitmap

            var gdt = tables->Gdt;
            var tssBase = (ulong)tss;
            gdt[0] = 0;
            gdt[KernelCodeSelector / 8] = KernelCodeDescriptor;
            gdt[KernelDataSelector / 8] = KernelDataDescriptor;
            gdt[TssSelector / 8] = (uint)(sizeof(TaskStateSegment) - 1)
                | ((tssBase & 0xFF_FFFF) << 16)
                | (TssAccess << 40)
                | (((tssBase >> 24) & 0xFF) << 56);
            gdt[TssSelector / 8 + 1] = tssBase >> 32;

            var idt = tables->Idt;
            for (var vector = 0; vector < ExceptionVectors; vector++)
            {
                var handler = tables->Stubs[vector];
                idt[vector] = new IdtGate
                {
                    OffsetLow = (ushort)handler,
                    Selector = KernelCodeSelector,
                    Ist = InterruptStackFor(vector),
                    TypeAttributes = InterruptGate,
                    OffsetMiddle = (ushort)(handler >> 16),
                    OffsetHigh = (uint)(handler >> 32),
                };
            }

            Instructions.LoadGdt(gdt, GdtEntries * sizeof(ulong) - 1, KernelCodeSelector, KernelDataSelector);
            Instructions.LoadTaskRegister(TssSelector);
            Instructions.LoadIdt(idt, (ushort)(IdtGates * sizeof(IdtGate) - 1));
        }

        public static TrapInfo Decode(TrapFrame* trapFrame)
        {
            var frame = (X64TrapFrame*)trapFrame;
            var vector = (int)frame->Vector;
            var name = VectorName(vector);
            if (vector == VectorPageFault)
            {
                var error = frame->ErrorCode;
                var access = (error & PageFaultInstructionFetch) != 0 ? MemoryAccess.Execute
                    : (error & PageFaultWrite) != 0 ? MemoryAccess.Write
                    : MemoryAccess.Read;
                var reason = (error & PageFaultPresent) != 0 ? FaultReason.Permission : FaultReason.NotMapped;
                return new TrapInfo(name, "vector", frame->Vector, frame->Rip, access, reason, true, frame->Cr2);
            }

            var kind = vector == VectorInvalidOpcode ? TrapKind.InvalidInstruction : TrapKind.Other;
            return new TrapInfo(kind, name, "vector", frame->Vector, frame->Rip);
        }

        public static int RegisterCount => ReportedRegisterCount;

        public static string RegisterName(int index) => index switch
        {
            0 => "rax",
            1 => "rbx",
            2 => "rcx",
            3 => "rdx",
            4 => "rsi",
            5 => "rdi",
            6 => "rbp",
            7 => "rsp",
            8 => "r8",
            9 => "r9",
            10 => "r10",
            11 => "r11",
            12 => "r12",
            13 => "r13",
            14 => "r14",
            15 => "r15",
            16 => "rip",
            17 => "rflags",
            18 => "cs",
            19 => "ss",
            20 => "error",
            21 => "cr2",
            _ => "?",
        };

        public static ulong RegisterValue(TrapFrame* trapFrame, int index)
        {
            var frame = (X64TrapFrame*)trapFrame;
            return index switch
            {
                0 => frame->Rax,
                1 => frame->Rbx,
                2 => frame->Rcx,
                3 => frame->Rdx,
                4 => frame->Rsi,
                5 => frame->Rdi,
                6 => frame->Rbp,
                7 => frame->Rsp,
                8 => frame->R8,
                9 => frame->R9,
                10 => frame->R10,
                11 => frame->R11,
                12 => frame->R12,
                13 => frame->R13,
                14 => frame->R14,
                15 => frame->R15,
                16 => frame->Rip,
                17 => frame->Rflags,
                18 => frame->Cs,
                19 => frame->Ss,
                20 => frame->ErrorCode,
                21 => frame->Cr2,
                _ => 0,
            };
        }

        private static byte InterruptStackFor(int vector) => vector switch
        {
            VectorDoubleFault => 1,
            VectorNmi => 2,
            VectorMachineCheck => 3,
            _ => 0,
        };

        // Intel SDM Vol. 3A, Table 6-1.
        private static string VectorName(int vector) => vector switch
        {
            0 => "#DE divide error",
            1 => "#DB debug",
            2 => "NMI non-maskable interrupt",
            3 => "#BP breakpoint",
            4 => "#OF overflow",
            5 => "#BR bound range exceeded",
            6 => "#UD invalid opcode",
            7 => "#NM device not available",
            8 => "#DF double fault",
            9 => "coprocessor segment overrun",
            10 => "#TS invalid TSS",
            11 => "#NP segment not present",
            12 => "#SS stack-segment fault",
            13 => "#GP general protection",
            14 => "#PF page fault",
            16 => "#MF x87 floating-point error",
            17 => "#AC alignment check",
            18 => "#MC machine check",
            19 => "#XM SIMD floating-point exception",
            20 => "#VE virtualization exception",
            21 => "#CP control protection",
            28 => "#HV hypervisor injection",
            29 => "#VC VMM communication",
            30 => "#SX security exception",
            _ => "reserved vector",
        };
    }
}
