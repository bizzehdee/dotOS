using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotKernel.Core.Security;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// Runs a program from the initrd as a process of its own (#30, #32): Init, and the syscall fuzzer in its test
    /// scenarios. The image base and stack top are randomised (<see cref="Aslr"/>). Returns how the process ended once
    /// its address space has been destroyed; a load that fails returns false with the loader's reason.
    /// </summary>
    internal static unsafe class UserProgram
    {
        [KernelAllocates]
        public static bool Run(string name, byte* arguments, int argumentsLength, out ProcessExit exit, out ElfLoadError error)
        {
            exit = default;
            error = ElfLoadError.None;
            if (!Initrd.TryFind(name, out var file, out var size))
            {
                error = ElfLoadError.TooSmall;
                return false;
            }

            var process = Process.TryCreate(name);
            if (process == null)
            {
                error = ElfLoadError.OutOfMemory;
                return false;
            }

            var bits = Aslr.AddressBits(HalMmu.UserLimit);
            var loadBase = Aslr.ImageBase(KernelRandom.Next(), bits);
            var stackTop = Aslr.StackTop(KernelRandom.Next(), bits);
            error = ElfLoader.Load(process, file, size, loadBase, stackTop, arguments, argumentsLength, out var start);
            if (error != ElfLoadError.None)
            {
                process.Space.Destroy();
                return false;
            }

            var thread = Scheduler.CreateUser(name, process.Space, start.Entry, start.StackPointer, start.Argument, start.ThreadPointer);
            thread.Process = process;
            process.MainThread = thread;
            KernelLog.Write(name);
            KernelLog.Write(": process ");
            KernelLog.WriteDecimal(process.Id);
            KernelLog.Write(", loaded at ");
            KernelLog.WriteHex(loadBase, 16);
            KernelLog.Write(", entry ");
            KernelLog.WriteHex(start.Entry, 16);
            KernelLog.Write(", stack top ");
            KernelLog.WriteHex(stackTop, 16);
            KernelLog.Write(", ");
            KernelLog.WriteDecimal(process.Space.MappedPages);
            KernelLog.WriteLine(" pages");

            Scheduler.Start(thread);
            var status = Scheduler.Join(thread);
            if (process.Exit.End == ProcessEnd.Running)
                process.Exit = new ProcessExit(ProcessEnd.Exited, status, default);
            process.Space.Destroy();
            exit = process.Exit;
            Kernel.Free(process.Space);
            Kernel.Free(process);
            return true;
        }

        /// <summary>The ASLR entropy, once at boot: "aslr: image base <a> bits, stack top <b> bits".</summary>
        public static void WriteReport()
        {
            var bits = Aslr.AddressBits(HalMmu.UserLimit);
            KernelLog.Write("aslr: ");
            KernelLog.WriteDecimal((ulong)bits);
            KernelLog.Write("-bit user half, image base ");
            KernelLog.WriteDecimal((ulong)Aslr.ImageEntropyBits(bits));
            KernelLog.Write(" bits, stack top ");
            KernelLog.WriteDecimal((ulong)Aslr.StackEntropyBits(bits));
            KernelLog.WriteLine(" bits of entropy");
        }
    }
}
