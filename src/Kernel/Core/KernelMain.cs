using System.Runtime.InteropServices;
using DotKernel.Core.Boot;
using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Mm;
using DotKernel.Core.Rt;
using DotKernel.Core.Threading;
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
            HalCheck.Verify<HalCpu, HalTrap, HalPlatform, HalMmu, HalIrq, HalTimer, HalContext>();
            HalPlatform.ConsoleInitialise();

            // Before any code that reads a GC static base or makes an interface call.
            RuntimeStartup.Initialise(layout);

            // Firmware can leave the console mid-line (riscv64's edk2 ends on its boot-options prompt),
            // so the kernel's first line starts on a fresh one.
            KernelLog.WriteLine();

            if (!requests->BaseRevision.IsSupported)
            {
                KernelLog.WriteLine("Limine did not accept base revision 6; halting.");
                HalCpu.Halt();
            }

            CommandLine.Capture(requests->ExecutableCmdline.Response);
            TestMode.Enabled = CommandLine.HasToken(TestMode.Token);
            KernelStacks.Describe(layout);
            HalTrap.Initialise(layout, requests, &KernelStacks.Containing);
            KernelSymbols.Load(requests->ExecutableFile.Response);
            StackCheck.Require(layout);
            FirmwareCheck.Require(requests->FirmwareType.Response);

            // Before anything that could use an instruction above the baseline.
            HalCpu.Detect(requests);
            if (!HalCpu.MeetsBaseline)
            {
                CpuReport.Write();
                KernelLog.Write("boot stopped: CPU lacks ");
                KernelLog.WriteLine(HalCpu.BaselineName);
                KernelStop.Stop(EmulatorExit.Failure);
            }

            HalCpu.EnableFeatures();

            KernelLog.WriteLine("Hello from C#");
            CommandLine.WriteWarning();

            CpuReport.Write();

            // Before any function with a stackalloc buffer runs, and before the page tables that map the
            // cookie read-only.
            StackCookie.Initialise(requests, layout);
            MemoryMapReport.Write(requests->MemoryMap.Response);
            PhysicalMemory.Initialise(requests);
            PhysicalMemory.WriteReport();
            FirmwareTables.Capture(requests);
            FirmwareTables.WriteReport();

            // Onto the kernel's own page tables. The symbol table is copied out of Limine's memory (the
            // command line was at the start); then nothing reads that memory any more, and it becomes
            // free frames.
            KernelAddressSpace.SwitchFromBootLoader(requests, layout);
            KernelSymbols.KeepAcrossReclaim();
            PhysicalMemory.ReclaimBootloaderMemory();
            KernelAddressSpace.WriteReport();
            PhysicalMemory.WriteReport();
            KernelHeap.Initialise();
            KernelHeap.WriteReport();
            KernelStacks.Initialise();
            Scheduler.Initialise();
            InterruptStartup.Initialise();
            TestScenario.RunIfRequested(layout);
            KernelStop.Succeed();
        }
    }
}
