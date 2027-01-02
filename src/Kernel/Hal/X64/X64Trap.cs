using System.Runtime.CompilerServices;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;
using DotKernel.Hal.Dwarf;

namespace DotKernel.Hal.X64
{
    internal sealed unsafe class X64Trap : IHalTrap
    {
        private const ushort KernelCodeSelector = 0x08;
        private const ushort KernelDataSelector = 0x10;
        // User data then user code, as SYSRET needs them (#28): STAR's SYSRET base + 8 is SS, + 16 is CS.
        internal const ushort UserDataSelector = 0x18 | 3;
        internal const ushort UserCodeSelector = 0x20 | 3;
        private const ushort TssSelector = 0x28;
        private const int GdtEntries = 7;
        private const int ExceptionVectors = 32;
        private const int IdtGates = 256;

        // 64-bit code (L), and data: present, DPL 0, 4 GiB limit (Intel SDM Vol. 3A, 3.4.5).
        private const ulong KernelCodeDescriptor = 0x00AF_9A00_0000_FFFF;
        private const ulong KernelDataDescriptor = 0x00CF_9200_0000_FFFF;

        // The same at DPL 3 (#29).
        private const ulong UserDataDescriptor = 0x00CF_F200_0000_FFFF;
        private const ulong UserCodeDescriptor = 0x00AF_FA00_0000_FFFF;

        // Present, DPL 0, 64-bit available TSS.
        private const ulong TssAccess = 0x89;

        // Present, DPL 0, 64-bit interrupt gate: entry clears IF.
        private const byte InterruptGate = 0x8E;

        // The same at DPL 3, for #BP only: int3 in user mode then raises #BP rather than #GP (#31), as on Linux. Every
        // other vector stays DPL 0, so `int n` from user mode is a #GP.
        private const byte UserInterruptGate = 0xEE;

        private const int VectorNmi = 2;
        private const int VectorDebug = 1;
        private const int VectorBreakpoint = 3;
        private const int VectorInvalidOpcode = 6;
        private const int VectorDoubleFault = 8;
        private const int VectorPageFault = 14;
        private const int VectorMachineCheck = 18;

        private const ulong PageFaultPresent = 1UL << 0;
        private const ulong PageFaultWrite = 1UL << 1;
        private const ulong PageFaultInstructionFetch = 1UL << 4;

        private const int ReportedRegisterCount = 22;

        // DWARF register numbers (System V AMD64 psABI, "DWARF Register Number Mapping").
        private const ulong DwarfRsp = 7;
        private const ulong DwarfReturnAddress = 16;

        // What backtraces need, kept by Initialise. Value types only, in static storage: the unwinder's
        // scratch space would need the stack-cookie helper on the stack.
        private static ulong s_stackLow;
        private static ulong s_stackHigh;
        private static delegate*<ulong, StackRange> s_stackContaining;
        private static byte* s_ehFrameStart;
        private static byte* s_ehFrameEnd;
        private static UnwindRegisters s_registers;
        private static UnwindWorkspace s_workspace;

        private static LoadedBitmaps s_bitmaps;

        private X64Trap()
        {
        }

        public static void Initialise(ImageLayout* layout, Requests* requests, delegate*<ulong, StackRange> stackContaining)
        {
            s_stackContaining = stackContaining;
            s_ehFrameStart = (byte*)layout->EhFrameStart;
            s_ehFrameEnd = (byte*)layout->EhFrameEnd;

            // Before the CPUs have numbers: the boot CPU's block is the first one, whatever its number will be.
            var tables = Instructions.TrapTables();
            LoadGdtAndTss(tables->CpuBlocks, tables->DoubleFaultStackTop, tables->NmiStackTop, tables->MachineCheckStackTop);

            var idt = tables->Idt;
            for (var vector = 0; vector < IdtGates; vector++)
            {
                var handler = tables->Stubs[vector];
                idt[vector] = new IdtGate
                {
                    OffsetLow = (ushort)handler,
                    Selector = KernelCodeSelector,
                    Ist = InterruptStackFor(vector),
                    TypeAttributes = vector == VectorBreakpoint ? UserInterruptGate : InterruptGate,
                    OffsetMiddle = (ushort)(handler >> 16),
                    OffsetHigh = (uint)(handler >> 32),
                };
            }

            Instructions.LoadIdt(idt, (ushort)(IdtGates * sizeof(IdtGate) - 1));
        }

        /// <summary>The boot CPU's tables again, after a sleep (#109). What its TSS says stays, with the running process's ports.</summary>
        public static void RestoreBootCpu()
        {
            var tables = Instructions.TrapTables();
            var tss = (TaskStateSegment*)tables->CpuBlocks;
            var ports = tss->IoMapBase;
            LoadGdtAndTss(tables->CpuBlocks, tables->DoubleFaultStackTop, tables->NmiStackTop, tables->MachineCheckStackTop);
            tss->IoMapBase = ports;

            Instructions.LoadIdt(tables->Idt, (ushort)(IdtGates * sizeof(IdtGate) - 1));
        }

        // Double fault, NMI and machine check each run on a stack of their own (IST1-3), one set per CPU.
        public static int TrapStacksPerCpu => 3;

        // Another CPU (#24): a GDT and TSS of its own, since loading a TSS marks its descriptor busy and the
        // IST stacks must be this CPU's, and the IDT every CPU shares.
        public static void InitialiseCpu(CpuLocal* local, ulong* trapStackTops)
        {
            for (var i = 0; i < TrapStacksPerCpu; i++)
                X64Mmu.ShareWithPrograms(trapStackTops[i] - IstStackBytes, IstStackBytes, PageFlags.Read | PageFlags.Write);
            LoadGdtAndTss(Block((int)local->Index), trapStackTops[0], trapStackTops[1], trapStackTops[2]);

            var idt = Instructions.TrapTables()->Idt;
            Instructions.LoadIdt(idt, (ushort)(IdtGates * sizeof(IdtGate) - 1));
        }

        /// <summary>
        /// The block of CPU <paramref name="index"/> (TrapTables.S). The boot CPU took the first one before it had a number, so the CPU
        /// that is number 0 has the boot CPU's, if that is another.
        /// </summary>
        internal static byte* Block(int index)
        {
            var boot = X64Smp.BootCpuIndex;
            var slot = index == boot ? 0 : index == 0 ? boot : index;
            return Instructions.TrapTables()->CpuBlocks + slot * BlockBytes;
        }

        /// <summary>Where a trap from user mode begins on that CPU while a program's own page tables are in use.</summary>
        internal static ulong EntryStackTop(int index) => (ulong)Block(index) + BlockBytes;

        private static void LoadGdtAndTss(byte* block, ulong doubleFaultStack, ulong nmiStack, ulong machineCheckStack)
        {
            var tss = (TaskStateSegment*)block;
            var gdt = (ulong*)(block + GdtOffset);
            tss->Ist1 = doubleFaultStack;
            tss->Ist2 = nmiStack;
            tss->Ist3 = machineCheckStack;
            tss->IoMapBase = NoPorts;
            ((byte*)tss)[TssBytes + IoBitmapBytes] = 0xFF;      // the bitmap's terminating byte (SDM vol. 1, 19.5.2)

            var tssBase = (ulong)tss;
            gdt[0] = 0;
            gdt[KernelCodeSelector / 8] = KernelCodeDescriptor;
            gdt[KernelDataSelector / 8] = KernelDataDescriptor;
            gdt[UserDataSelector / 8] = UserDataDescriptor;
            gdt[UserCodeSelector / 8] = UserCodeDescriptor;
            gdt[TssSelector / 8] = (uint)(TssBytes + IoBitmapBytes)
                | ((tssBase & 0xFF_FFFF) << 16)
                | (TssAccess << 40)
                | (((tssBase >> 24) & 0xFF) << 56);
            gdt[TssSelector / 8 + 1] = tssBase >> 32;

            Instructions.LoadGdt(gdt, GdtEntries * sizeof(ulong) - 1, KernelCodeSelector, KernelDataSelector);
            Instructions.LoadTaskRegister(TssSelector);
        }

        /// <summary>
        /// The running process's I/O permission bitmap into CPU <paramref name="index"/>'s TSS (#54): copied only when
        /// <paramref name="key"/> differs from what the TSS holds; null moves the map past the TSS's limit, so every port
        /// faults. The CPU reads the map at each I/O instruction, so no reload is needed.
        /// </summary>
        internal static void SetIoBitmap(int index, byte* bitmap, ulong key)
        {
            fixed (LoadedBitmaps* table = &s_bitmaps)
            {
                var tss = (TaskStateSegment*)Block(index);
                if (bitmap == null)
                {
                    tss->IoMapBase = NoPorts;
                    return;
                }

                if (table->Key[index] != key)
                {
                    var target = (ulong*)((byte*)tss + TssBytes);
                    var source = (ulong*)bitmap;
                    for (var i = 0; i < IoBitmapBytes / 8; i++)
                        target[i] = source[i];
                    table->Key[index] = key;
                }

                tss->IoMapBase = TssBytes;
            }
        }

        public static bool FromUser(TrapFrame* frame) => (((X64TrapFrame*)frame)->Cs & 3) != 0;

        /// <summary>Where a trap from user mode on CPU <paramref name="index"/> starts its stack (#29).</summary>
        internal static void SetUserEntryStack(int index, ulong top)
        {
            ((TaskStateSegment*)Block(index))->Rsp0 = X64Cpu.IsolatesPrograms ? EntryStackTop(index) : top;
        }

        // The stubs have no frame, so returning from one takes only the return address.
        public static bool TryLeaveDeviceAccess(TrapFrame* frame)
        {
            var f = (X64TrapFrame*)frame;
            if (f->Rip < Instructions.MmioFirst() || f->Rip >= Instructions.MmioEnd())
                return false;
            f->Rip = *(ulong*)f->Rsp;
            f->Rsp += sizeof(ulong);
            return true;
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

            if (vector == VectorDoubleFault)
                return TrapInfo.DoubleFault(name, "vector", frame->Vector, frame->Rip, frame->Cr2);

            if (frame->Vector == X64Syscall.Vector)
                return new TrapInfo(TrapKind.Syscall, "syscall", "vector", frame->Vector, frame->Rip);

            var kind = vector switch
            {
                VectorInvalidOpcode => TrapKind.InvalidInstruction,
                VectorDebug when (frame->Rflags & TrapFlag) != 0 => TrapKind.Step,
                VectorBreakpoint => TrapKind.Breakpoint,
                >= ExceptionVectors => TrapKind.Interrupt,
                _ => TrapKind.Other,
            };
            return new TrapInfo(kind, name, "vector", frame->Vector, frame->Rip);
        }

        // #BP is a trap, not a fault: the saved rip already follows the int3.
        public static void ResumePastBreakpoint(TrapFrame* frame)
        {
        }

        // int3 is one byte. The two-byte form, int 3, which no compiler makes, ends up in its second.
        public static void RestartBreakpoint(TrapFrame* frame) => ((X64TrapFrame*)frame)->Rip--;

        // CF, PF, AF, ZF, SF, DF and OF: what user code may change in RFLAGS (#41). IF, IOPL, TF, AC and the rest stay.
        private const ulong ArithmeticFlags = 0x0CD5;

        // RFLAGS.TF: the CPU traps after the next instruction. Programs can set it as well, which has no effect (TrapDispatcher).
        private const ulong TrapFlag = 1UL << 8;

        public static bool CanStep => true;

        public static void BeginStep(TrapFrame* trapFrame, bool first)
        {
            var frame = (X64TrapFrame*)trapFrame;
            frame->Rflags |= TrapFlag;
            if (frame->Vector == SyscallVector)
                frame->Vector = ReturnThroughIretq;         // the trap comes after the next instruction, not after sysretq
        }

        public static void PauseStep(TrapFrame* trapFrame, bool ended)
        {
            if (ended)
                ((X64TrapFrame*)trapFrame)->Rflags &= ~TrapFlag;
        }

        // Any vector but the syscall's (TrapEntry.S's SYSCALL_VECTOR): the return then goes through iretq, which restores rcx
        // and r11 from the frame; sysretq would load them with rip and RFLAGS instead.
        private const ulong SyscallVector = 0x100;
        private const ulong ReturnThroughIretq = 0x101;

        // ThreadRegisters.General uses DWARF numbers: rax, rdx, rcx, rbx, rsi, rdi, rbp, (rsp), r8-r15.
        public static void ReadUserRegisters(TrapFrame* trapFrame, ulong threadPointer, DotOS.Abi.ThreadRegisters* state)
        {
            var frame = (X64TrapFrame*)trapFrame;
            *state = default;
            state->General[0] = frame->Rax;
            state->General[1] = frame->Rdx;
            state->General[2] = frame->Rcx;
            state->General[3] = frame->Rbx;
            state->General[4] = frame->Rsi;
            state->General[5] = frame->Rdi;
            state->General[6] = frame->Rbp;
            state->General[8] = frame->R8;
            state->General[9] = frame->R9;
            state->General[10] = frame->R10;
            state->General[11] = frame->R11;
            state->General[12] = frame->R12;
            state->General[13] = frame->R13;
            state->General[14] = frame->R14;
            state->General[15] = frame->R15;
            state->ProgramCounter = frame->Rip;
            state->StackPointer = frame->Rsp;
            state->Flags = frame->Rflags & ~TrapFlag;
            state->ThreadPointer = threadPointer;
        }

        public static ulong WriteUserRegisters(TrapFrame* trapFrame, DotOS.Abi.ThreadRegisters* state)
        {
            var frame = (X64TrapFrame*)trapFrame;
            frame->Rax = state->General[0];
            frame->Rdx = state->General[1];
            frame->Rcx = state->General[2];
            frame->Rbx = state->General[3];
            frame->Rsi = state->General[4];
            frame->Rdi = state->General[5];
            frame->Rbp = state->General[6];
            frame->R8 = state->General[8];
            frame->R9 = state->General[9];
            frame->R10 = state->General[10];
            frame->R11 = state->General[11];
            frame->R12 = state->General[12];
            frame->R13 = state->General[13];
            frame->R14 = state->General[14];
            frame->R15 = state->General[15];
            frame->Rip = state->ProgramCounter;
            frame->Rsp = state->StackPointer;
            frame->Rflags = (frame->Rflags & ~ArithmeticFlags) | (state->Flags & ArithmeticFlags);
            if (frame->Vector == SyscallVector)
                frame->Vector = ReturnThroughIretq;
            return state->ThreadPointer;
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

        public static int Backtrace(TrapFrame* trapFrame, ulong* programCounters, int capacity)
        {
            var frame = (X64TrapFrame*)trapFrame;
            SelectStack(frame->Rsp);
            fixed (UnwindRegisters* registers = &s_registers)
            {
                *registers = default;
                var values = registers->Values;
                values[0] = frame->Rax;
                values[1] = frame->Rdx;
                values[2] = frame->Rcx;
                values[3] = frame->Rbx;
                values[4] = frame->Rsi;
                values[5] = frame->Rdi;
                values[6] = frame->Rbp;
                values[7] = frame->Rsp;
                values[8] = frame->R8;
                values[9] = frame->R9;
                values[10] = frame->R10;
                values[11] = frame->R11;
                values[12] = frame->R12;
                values[13] = frame->R13;
                values[14] = frame->R14;
                values[15] = frame->R15;
                values[16] = frame->Rip;
                return Walk(registers, programCounters, capacity, firstIsTrap: true);
            }
        }

        // Not inlined, so the walk starts from this method's own frame and its first step reaches the caller.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int BacktraceFromHere(ulong* programCounters, int capacity)
        {
            var here = 0UL;
            SelectStack((ulong)&here);
            fixed (UnwindRegisters* registers = &s_registers)
            {
                *registers = default;
                Instructions.CaptureRegisters(registers->Values);
                if (Step(registers, isReturnAddress: true) != UnwindResult.Stepped)
                    return 0;
                return Walk(registers, programCounters, capacity, firstIsTrap: false);
            }
        }

        // A walk reads only the stack it starts on: the boot stack, a thread's or the emergency stack, as the
        // kernel's lookup says. An address on none leaves nothing readable, so the walk stops at once.
        private static void SelectStack(ulong address)
        {
            var range = s_stackContaining(address);
            s_stackLow = range.Low;
            s_stackHigh = range.High;
        }

        private static int Walk(UnwindRegisters* registers, ulong* programCounters, int capacity, bool firstIsTrap)
        {
            var count = 0;
            var isReturnAddress = !firstIsTrap;
            while (count < capacity)
            {
                var pc = registers->Values[DwarfReturnAddress];
                if (pc == 0)
                    break;
                programCounters[count++] = pc;

                var result = Step(registers, isReturnAddress);
                if (result == UnwindResult.NoFrameInformation && !isReturnAddress)
                {
                    // A trap at an address no FDE covers (a call through a bad pointer, a jump to data):
                    // take it as just called, with its return address on top of the stack.
                    var rsp = registers->Values[DwarfRsp];
                    if (!CfiUnwinder.TryReadStack(rsp, s_stackLow, s_stackHigh, out var returnAddress))
                        break;
                    registers->Values[DwarfReturnAddress] = returnAddress;
                    registers->Values[DwarfRsp] = rsp + sizeof(ulong);
                }
                else if (result != UnwindResult.Stepped)
                {
                    break;
                }

                isReturnAddress = true;
            }

            return count;
        }

        // A return address points after its call, which may be the last instruction of a function, so
        // its FDE is found through the byte before it.
        private static UnwindResult Step(UnwindRegisters* registers, bool isReturnAddress)
        {
            var pc = registers->Values[DwarfReturnAddress];
            var ehFrame = new EhFrame(s_ehFrameStart, s_ehFrameEnd);
            fixed (UnwindWorkspace* workspace = &s_workspace)
            {
                return CfiUnwinder.Step(
                    ehFrame, registers, isReturnAddress ? pc - 1 : pc, DwarfRsp, s_stackLow, s_stackHigh, workspace);
            }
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
            >= ExceptionVectors => "interrupt",
            _ => "reserved vector",
        };

        // A CPU's block: a TSS (104 bytes), its I/O permission bitmap (8 KiB, one bit per port), the terminating 0xFF byte, the GDT,
        // and the entry stack, which has the rest: some 3900 bytes, of which a frame and a register are used.
        private const ushort TssBytes = 104;
        private const int IoBitmapBytes = 8192;
        private const int GdtOffset = 8304;
        internal const int BlockBytes = 12288;
        private const ulong IstStackBytes = 16384;

        // Where a TSS says that its bitmap is when no port is open: past its limit, so that every port faults in user mode.
        private const ushort NoPorts = GdtOffset;

        // The key of the bitmap that each CPU's TSS holds (#54).
        private struct LoadedBitmaps
        {
            public fixed ulong Key[IHalSmp.MaxCpus];
        }
    }
}
