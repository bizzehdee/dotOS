using System.Runtime.InteropServices;
using DotKernel.Core.Boot;
using DotKernel.Core.Debug;
using DotKernel.Hal;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core
{
    internal static unsafe class KernelMain
    {
        // Called by the architecture's entry stub (Hal/<Arch>/Entry.S), on the boot stack, with Limine's
        // answered requests and the linker-provided image layout.
        [UnmanagedCallersOnly(EntryPoint = "kmain")]
        private static void Run(Requests* requests, ImageLayout* layout)
        {
            HalCheck.Verify<HalCpu, HalTrap, HalPlatform>();
            HalPlatform.ConsoleInitialise();

            if (!requests->BaseRevision.IsSupported)
            {
                KernelLog.WriteLine("Limine did not accept base revision 6; halting.");
                HalCpu.Halt();
            }

            TestMode.Enabled = CommandLine.HasToken(requests->ExecutableCmdline.Response, TestMode.Token);
            HalTrap.Initialise(layout);
            KernelSymbols.Load(requests->ExecutableFile.Response);
            StackCheck.Require(layout);
            FirmwareCheck.Require(requests->FirmwareType.Response);

            // Before anything that could use an instruction above the baseline.
            HalCpu.Detect();
            if (!HalCpu.MeetsBaseline)
            {
                CpuReport.Write();
                KernelLog.Write("boot stopped: CPU lacks ");
                KernelLog.WriteLine(HalCpu.BaselineName);
                KernelStop.Stop(EmulatorExit.Failure);
            }

            HalCpu.EnableFeatures();

            KernelLog.WriteLine("Hello from C#");

            CpuReport.Write();
            MemoryMapReport.Write(requests->MemoryMap.Response);
            TestScenario.RunIfRequested(requests->ExecutableCmdline.Response, layout);
            KernelStop.Succeed();
        }
    }
}
