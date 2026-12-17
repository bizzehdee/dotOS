using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// A fault in user mode (#31): any trap from user mode that is not an interrupt or a syscall. It ends only the process
    /// it happened in: the faulting thread exits with <see cref="KilledExitCode"/>, the process's other threads are asked
    /// to exit, and the process keeps an exit record for its supervisor (the kernel, until M7), which is logged. The
    /// kernel never walks a user stack, so the report has no backtrace. Reclaiming the address space falls to whoever
    /// waits for the process once its last thread has gone.
    /// </summary>
    internal static unsafe class ProcessFaults
    {
        /// <summary>The exit code of a thread a fault killed.</summary>
        public const ulong KilledExitCode = 0xFFFF_FFFF_FFFF_FFFF;

        /// <summary>From the trap handler, the CPU's handling mark already cleared. Never returns.</summary>
        public static void Kill(TrapFrame* frame, in TrapInfo trap)
        {
            var thread = Scheduler.Current;
            var process = thread.Process;

            KernelLog.Write("process ");
            if (process != null)
            {
                KernelLog.WriteDecimal(process.Id);
                KernelLog.Write(" (");
                KernelLog.Write(process.Name);
                KernelLog.Write(")");
            }
            else
            {
                KernelLog.WriteDecimal(thread.Space.Owner);
            }

            KernelLog.Write(" killed by a fault in thread ");
            KernelLog.WriteLine(thread.Name);
            Panic.WriteTrap(trap);
            Panic.WriteRegisters(frame);

            if (process != null)
            {
                process.Exit = new ProcessExit(ProcessEnd.Faulted, KilledExitCode, trap);
                var main = process.MainThread;
                if (main != null && main != thread)
                    Scheduler.RequestExit(main);
            }

            Scheduler.ExitCurrent(KilledExitCode);
        }
    }
}
