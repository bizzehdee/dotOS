using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotKernel.Abi;
using DotKernel.Core.Rt;

namespace DotKernel.User.Runtime
{
    /// <summary>
    /// A user program's start (#30). The architecture's <c>_start</c> (Runtime/&lt;Arch&gt;/Start.S) sets the stack
    /// cookie from the kernel's random bytes and calls <see cref="Run"/> with the <see cref="StartInfo"/>. The program
    /// exports its entry point as <c>dk_app_main</c> (an <c>[UnmanagedCallersOnly]</c> method returning its exit code);
    /// when it returns, its thread ends with that code.
    /// </summary>
    internal static unsafe class Start
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_ready_to_run_header")]
        private static extern byte* ReadyToRunHeader();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_app_main")]
        private static extern int AppMain();

        /// <summary>What the kernel passed; null until <see cref="Run"/>.</summary>
        internal static StartInfo* Info { get; private set; }

        [UnmanagedCallersOnly(EntryPoint = "dk_user_start")]
        private static void Run(StartInfo* info)
        {
            if (info->Magic != StartInfo.ExpectedMagic || info->Version != StartInfo.CurrentVersion)
                Syscalls.ThreadExit(ExitCodes.BadStartInfo);
            Info = info;
            RuntimeStartup.Initialise(ReadyToRunHeader());
            Syscalls.ThreadExit((ulong)(uint)AppMain());
        }
    }
}
