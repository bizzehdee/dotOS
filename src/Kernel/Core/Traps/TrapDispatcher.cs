using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Traps
{
    // Where every architecture's trap stubs land. In M1 every trap is fatal: the kernel prints what
    // happened and the interrupted registers, then stops (#11 adds the backtrace).
    internal static unsafe class TrapDispatcher
    {
        private const int RegistersPerLine = 3;

        private static bool s_handling;

        [UnmanagedCallersOnly(EntryPoint = "dk_trap_dispatch")]
        private static void Dispatch(TrapFrame* frame)
        {
            // A fault while reporting a fault would recurse until the stack is gone; stop at once.
            if (s_handling)
            {
                KernelLog.WriteLine();
                KernelLog.WriteLine("boot stopped: trap while handling a trap");
                KernelStop.Stop(EmulatorExit.Failure);
            }

            s_handling = true;
            var trap = HalTrap.Decode(frame);
            WriteTrap(trap);
            WriteRegisters(frame);
            KernelStop.Fail("unhandled trap");
        }

        private static void WriteTrap(in TrapInfo trap)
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

        private static void WriteRegisters(TrapFrame* frame)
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
    }
}
