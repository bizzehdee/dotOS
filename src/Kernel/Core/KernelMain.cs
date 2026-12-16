using System.Runtime.InteropServices;
using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core
{
    internal static unsafe class KernelMain
    {
        // On the kernel command line, ends the emulator after the greeting so automated tests finish.
        private const string TestExitToken = "dk.test-exit";

        // Called by the architecture's entry stub (Hal/<Arch>/Entry.S) with Limine's answered requests.
        [UnmanagedCallersOnly(EntryPoint = "kmain")]
        private static void Run(Requests* requests)
        {
            HalCheck.Verify<HalCpu, HalPlatform>();
            HalPlatform.ConsoleInitialise();

            if (!requests->BaseRevision.IsSupported)
            {
                KernelLog.WriteLine("Limine did not accept base revision 6; halting.");
                HalCpu.Halt();
            }

            KernelLog.WriteLine("Hello from C#");

            if (CommandLine.HasToken(requests->ExecutableCmdline.Response, TestExitToken))
                HalPlatform.ExitEmulator();

            HalCpu.Halt();
        }
    }
}
