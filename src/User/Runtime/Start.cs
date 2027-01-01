using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotOS.Abi;
using DotKernel.Core.Rt;

namespace DotOS.User.Runtime
{
    /// <summary>
    /// A user program's start (#30, #42). The architecture's <c>_start</c> (Runtime/&lt;Arch&gt;/Start.S) sets the stack
    /// cookie from the kernel's random bytes and calls <see cref="Run"/> with the <see cref="StartInfo"/>. Run sets up the
    /// page heap, the main thread's record and the image's statics, then calls the program's <c>Main</c> through the entry
    /// point ILC generates for it (<c>__managed__Main</c>), with the argument string split at spaces; when Main returns,
    /// the main thread ends with its result.
    /// </summary>
    internal static unsafe class Start
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_ready_to_run_header")]
        private static extern byte* ReadyToRunHeader();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("__managed__Main")]
        private static extern int ManagedMain(int argc, byte** argv);

        /// <summary>What the kernel passed; null until <see cref="Run"/>.</summary>
        internal static StartInfo* Info { get; private set; }

        [UnmanagedCallersOnly(EntryPoint = "dk_user_start")]
        private static void Run(StartInfo* info)
        {
            if (info->Magic != StartInfo.ExpectedMagic || info->Version != StartInfo.CurrentVersion)
                Syscalls.ThreadExit(ExitCodes.BadStartInfo);
            Info = info;

            // The stack cookie took the first 8 random bytes; the heap's place takes the other 8.
            if (!ImageTls.Initialise(info->ImageBase) || !PageHeap.Initialise((int)info->AddressBits, *(ulong*)(info->Random + 8))
                || !Thread.InitialiseMain(info))
                Syscalls.ThreadExit(ExitCodes.RuntimeFailure);
            Allocation.Initialise();

            var header = ReadyToRunHeader();
            RuntimeStartup.Initialise(header);
            ThreadStaticTypes.Initialise(header);
            Gc.Roots.Initialise(header);
            Exceptions.ExceptionDispatch.Initialise();

            var length = (int)info->ArgumentsLength;
            var strings = stackalloc byte[StartInfo.ArgumentsCapacity + 2];
            var argv = stackalloc byte*[CommandLine.ArgvCapacity(StartInfo.ArgumentsCapacity)];
            var argc = CommandLine.Split(info->Arguments, length, strings, argv);
            var code = ManagedMain(argc, argv);

            Allocation.GiveBackBlocks(Thread.CurrentRecord);
            // The main thread's stack stays mapped, but nothing on it is live any more: the collector skips it.
            LiveThreads.EndMain((ulong)(uint)code);
            Thread.CurrentRecord->State = ThreadRecord.Exiting;
            Syscalls.ThreadExit((ulong)(uint)code);
        }
    }
}
