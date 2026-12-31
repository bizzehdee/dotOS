using System.Threading;
using DotKernel.Core.Smp;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Debug
{
    // The kernel's last words (plan §18, "Panics"): what went wrong, the registers when it was a trap,
    // and a backtrace named from the kernel's own symbols. Then boot stops.
    internal static unsafe class Panic
    {
        private const int MaxFrames = 32;
        private const int RegistersPerLine = 3;

        private static int s_panickingCpu;      // the panicking CPU's index + 1, or 0
        private static FrameAddresses s_frames;

        public static void FromTrap(TrapFrame* frame, in TrapInfo trap, string reason = "unhandled trap")
        {
            Begin(reason);
            WriteTrap(trap);
            WriteRegisters(frame);
            fixed (FrameAddresses* frames = &s_frames)
                WriteBacktrace(frames->Values, HalTrap.Backtrace(frame, frames->Values, MaxFrames), firstIsExact: true);
            KernelStop.Fail(reason);
        }

        // The trap entry found a frame about to land in a stack guard (arm64, riscv64): the registers were
        // never saved, so the report is the pc, the address that faulted, and where the frame would have gone.
        public static void StackOverflow(ulong frameAddress, ulong programCounter, ulong faultAddress)
        {
            Begin("kernel stack overflow");
            KernelLog.Write("  frame would start at ");
            KernelLog.WriteHex(frameAddress, 16);
            KernelLog.Write(", in the guard below a kernel stack; fault address ");
            KernelLog.WriteHex(faultAddress, 16);
            KernelLog.WriteLine();
            KernelLog.Write("  pc: ");
            KernelLog.WriteHex(programCounter, 16);
            if (KernelSymbols.TryFind(programCounter, out var symbol))
            {
                KernelLog.Write(" ");
                KernelLog.WriteAscii(symbol.Name, symbol.NameLength);
                KernelLog.Write("+");
                KernelLog.WriteHex(programCounter - symbol.Value, 1);
            }

            KernelLog.WriteLine();
            KernelStop.Fail("kernel stack overflow");
        }

        public static void Now(string reason)
        {
            Begin(reason);
            fixed (FrameAddresses* frames = &s_frames)
                WriteBacktrace(frames->Values, HalTrap.BacktraceFromHere(frames->Values, MaxFrames), firstIsExact: false);
            KernelStop.Fail(reason);
        }

        // A panic about values of one or two types (a failed cast, an exception), each named by its
        // MethodTable's symbol when the symbol table has one, and by address otherwise.
        public static void WithTypes(string reason, string firstLabel, ulong firstType, string secondLabel = null, ulong secondType = 0)
        {
            Begin(reason);
            WriteType(firstLabel, firstType);
            if (secondLabel != null)
                WriteType(secondLabel, secondType);
            fixed (FrameAddresses* frames = &s_frames)
                WriteBacktrace(frames->Values, HalTrap.BacktraceFromHere(frames->Values, MaxFrames), firstIsExact: false);
            KernelStop.Fail(reason);
        }

        private static void WriteType(string label, ulong type)
        {
            KernelLog.Write("  ");
            KernelLog.Write(label);
            KernelLog.Write(": ");
            if (type != 0 && KernelSymbols.TryFindData(type, out var symbol) && symbol.Value == type)
            {
                KernelLog.WriteAscii(symbol.Name, symbol.NameLength);
                KernelLog.Write(" ");
            }

            KernelLog.WriteHex(type, 16);
            KernelLog.WriteLine();
        }

        // A panic raised while one is being reported (a fault in the unwinder, say) stops at once.
        // With several CPUs (#24) the first panic wins: the others are stopped with the Stop IPI, and a CPU
        // that panics after the first halts without printing over its report.
        private static void Begin(string reason)
        {
            HalCpu.DisableInterrupts();
            var self = Cpus.Ready ? Cpus.CurrentIndex : 0;
            var first = Interlocked.CompareExchange(ref s_panickingCpu, self + 1, 0);
            if (first == self + 1)
            {
                KernelLog.WriteLine();
                KernelLog.Write("boot stopped: panic while panicking: ");
                KernelLog.WriteLine(reason);
                KernelStop.Stop(EmulatorExit.Failure);
            }

            if (first != 0)
                HalCpu.Halt();

            KernelLog.StopBuffering();
            Cpus.StopOthers();
            KernelLog.Write("panic: ");
            KernelLog.WriteLine(reason);
            if (Cpus.Ready && Cpus.Count > 1)
            {
                KernelLog.Write("  on CPU ");
                KernelLog.WriteDecimal((ulong)self);
                KernelLog.WriteLine();
            }

            // For whoever looks an address up in kernel.elf (#105). Nothing runs after a panic that could make use of it.
            KernelLog.Write("  kernel moved by ");
            KernelLog.WriteHex(KernelSymbols.Slide, 8);
            KernelLog.WriteLine();
        }

        /// <summary>The trap's kind, cause, access and pc, as a panic writes them; also the user-fault report (#31).</summary>
        internal static void WriteTrap(in TrapInfo trap)
        {
            KernelLog.Write("trap: ");
            KernelLog.WriteLine(KindName(trap.Kind));

            KernelLog.Write("  cause: ");
            KernelLog.Write(trap.Name);
            KernelLog.Write(" (");
            KernelLog.Write(trap.CodeName);
            KernelLog.Write(" ");
            KernelLog.WriteHex(trap.Code, 2);
            KernelLog.WriteLine(")");

            if (trap.Kind == TrapKind.MemoryFault)
            {
                KernelLog.Write("  access: ");
                KernelLog.Write(AccessName(trap.Access));
                if (trap.HasAddress)
                {
                    KernelLog.Write(" of ");
                    KernelLog.WriteHex(trap.Address, 16);
                }
                else
                {
                    KernelLog.Write(" of an unknown address");
                }

                KernelLog.Write(", ");
                KernelLog.WriteLine(ReasonName(trap.Reason));
            }

            KernelLog.Write("  pc: ");
            KernelLog.WriteHex(trap.ProgramCounter, 16);
            KernelLog.WriteLine();
        }

        /// <summary>Every register the trap saved, as a panic writes them; also the user-fault report (#31).</summary>
        internal static void WriteRegisters(TrapFrame* frame)
        {
            KernelLog.WriteLine("registers:");
            var count = HalTrap.RegisterCount;
            for (var i = 0; i < count; i++)
            {
                KernelLog.Write("  ");
                KernelLog.Write(HalTrap.RegisterName(i));
                KernelLog.Write(" ");
                KernelLog.WriteHex(HalTrap.RegisterValue(frame, i), 16);
                if (i % RegistersPerLine == RegistersPerLine - 1 || i == count - 1)
                    KernelLog.WriteLine();
            }
        }

        // One line per frame: "#n 0x<address> <symbol>+0x<offset>", or "?" when no symbol holds it.
        // A return address points after its call, so it is looked up through the byte before it.
        private static void WriteBacktrace(ulong* addresses, int count, bool firstIsExact)
        {
            KernelLog.WriteLine("backtrace:");
            for (var i = 0; i < count; i++)
            {
                var address = addresses[i];
                var lookup = i == 0 && firstIsExact ? address : address - 1;
                KernelLog.Write("  #");
                KernelLog.WriteDecimal((ulong)i);
                KernelLog.Write(" ");
                KernelLog.WriteHex(address, 16);
                KernelLog.Write(" ");
                if (KernelSymbols.TryFind(lookup, out var symbol))
                {
                    KernelLog.WriteAscii(symbol.Name, symbol.NameLength);
                    KernelLog.Write("+");
                    KernelLog.WriteHex(address - symbol.Value, 1);
                }
                else
                {
                    KernelLog.Write("?");
                }

                KernelLog.WriteLine();
            }

            if (count == 0)
                KernelLog.WriteLine("  (no frames)");
        }

        private static string KindName(TrapKind kind) => kind switch
        {
            TrapKind.MemoryFault => "memory fault",
            TrapKind.InvalidInstruction => "invalid instruction",
            _ => "unexpected exception",
        };

        private static string AccessName(MemoryAccess access) => access switch
        {
            MemoryAccess.Read => "read",
            MemoryAccess.Write => "write",
            _ => "execute",
        };

        private static string ReasonName(FaultReason reason) => reason switch
        {
            FaultReason.NotMapped => "not mapped",
            FaultReason.Permission => "permission denied",
            _ => "other",
        };

        private struct FrameAddresses
        {
            public fixed ulong Values[MaxFrames];
        }
    }
}
