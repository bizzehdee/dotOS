using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// Starts Init, the first user process (#30): loads `init` from the initrd into a new process, runs it, waits for it
    /// and reports how it ended. A load that fails stops boot with the loader's reason. The load address and stack top
    /// are fixed until #32 randomises them.
    /// </summary>
    internal static unsafe class InitProcess
    {
        private const ulong LoadBase = 0x0000_0000_0040_0000;
        private const ulong StackTop = 0x0000_0000_8000_0000;

        public static void Run(string arguments)
        {
            if (InterruptStartup.Available)
                HalCpu.EnableInterrupts();
            if (!Initrd.TryFind("init", out var file, out var size))
                Stop("the initrd holds no init");

            var process = Process.TryCreate("init");
            if (process == null)
                Stop("no memory for its address space");
            var error = ElfLoader.Load(process, file, size, LoadBase, StackTop, arguments, out var start);
            if (error != ElfLoadError.None)
                Stop(ElfLoader.Describe(error));

            var thread = Scheduler.CreateUser("init", process.Space, start.Entry, start.StackPointer, start.Argument, start.ThreadPointer);
            thread.Process = process;
            process.MainThread = thread;
            KernelLog.Write("init: process ");
            KernelLog.WriteDecimal(process.Id);
            KernelLog.Write(", loaded at ");
            KernelLog.WriteHex(LoadBase, 16);
            KernelLog.Write(", entry ");
            KernelLog.WriteHex(start.Entry, 16);
            KernelLog.Write(", ");
            KernelLog.WriteDecimal(process.Space.MappedPages);
            KernelLog.WriteLine(" pages");

            Scheduler.Start(thread);
            var status = Scheduler.Join(thread);
            if (process.Exit.End == ProcessEnd.Running)
                process.Exit = new ProcessExit(ProcessEnd.Exited, status, default);
            process.Space.Destroy();

            // The kernel is Init's supervisor until M7: it reports how Init ended and keeps going (decided 2026-12-17;
            // the reboot-on-Init-death policy arrives with supervision in M9).
            if (process.Exit.End == ProcessEnd.Faulted)
            {
                KernelLog.Write("init was killed: ");
                KernelLog.WriteLine(process.Exit.Trap.Name);
            }
            else
            {
                KernelLog.Write("init exited with status ");
                KernelLog.WriteDecimal(process.Exit.Code);
                KernelLog.WriteLine();
            }

            var check = Scheduler.Create("after-init", &AfterInit, 0);
            Scheduler.Start(check);
            Scheduler.Join(check);
            KernelLog.WriteLine("kernel still running after init ended");
        }

        // Proof that the kernel still schedules work: a thread that sleeps and returns.
        private static void AfterInit(nint unused) => Scheduler.Sleep(10_000_000);

        private static void Stop(string reason)
        {
            KernelLog.Write("boot stopped: init: ");
            KernelLog.WriteLine(reason);
            KernelStop.Stop(EmulatorExit.Failure);
        }
    }
}
