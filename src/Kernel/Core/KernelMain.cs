using System.Runtime.InteropServices;
using DotKernel.Core.Boot;
using DotKernel.Core.Debug;
using DotKernel.Core.Security;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Mm;
using DotKernel.Core.Rt;
using DotKernel.Core.Smp;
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
            HalCheck.Verify<HalCpu, HalTrap, HalPlatform, HalMmu, HalIrq, HalTimer, HalContext, HalSmp, HalSyscall, HalIommu>();
            HalPlatform.ConsoleInitialise(requests);

            // Before any code that reads a GC static base or makes an interface call.
            RuntimeStartup.Initialise((byte*)layout->ReadyToRunHeader);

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
            KernelSymbols.Load(requests->ExecutableFile.Response, layout->Slide);
            BootVolume.Capture(requests->ExecutableFile.Response, requests->FirmwareType.Response);
            StackCheck.Require(layout);
            FirmwareCheck.Require(requests->FirmwareType.Response);
            BootVolume.WriteReport(requests->ExecutableFile.Response);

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
            HalSyscall.InitialiseCpu();

            KernelLog.WriteLine("Hello from C#");
            CommandLine.WriteWarning();

            CpuReport.Write();

            // Before any function with a stackalloc buffer runs, and before the page tables that map the
            // cookie read-only.
            StackCookie.Initialise(requests, layout);
            HalCpu.StartSigningReturns(KernelRandom.Next(), KernelRandom.Next(), &Continue, requests, layout);
        }

        // On the same stack; kmain waits below for good.
        private static void Continue(Requests* requests, ImageLayout* layout)
        {
            MemoryMapReport.Write(requests->MemoryMap.Response);
            PhysicalMemory.Initialise(requests);
            PhysicalMemory.WriteReport();
            FirmwareTables.Capture(requests);
            FirmwareTables.WriteReport();

            // Onto the kernel's own page tables. The symbol table is copied out of Limine's memory (the
            // command line was at the start).
            KernelAddressSpace.SwitchFromBootLoader(requests, layout);
            HalPlatform.ConsoleUseKernelTables(&KernelAddressSpace.MapDevice);
            KernelSymbols.KeepAcrossReclaim();
            Initrd.Capture(requests);
            Initrd.WriteReport();
            KernelAddressSpace.WriteReport();
            KernelHeap.Initialise();
            KernelHeap.WriteReport();
            KernelStacks.Initialise();
            Cpus.Initialise(requests, layout);
            Scheduler.Initialise();
            InterruptStartup.Initialise();

            // The other CPUs are parked in Limine's memory, and its MP response is there too, so it is
            // reclaimed only once every CPU runs on the kernel's own tables and stack (#24). They need the
            // interrupt controller and the calibrated timer.
            Cpus.WriteReport();
            Topology.Initialise();
            Topology.DescribeThisCpu();
            HalCpu.GuardSpeculation(InterruptStartup.Platform);
            SpeculationReportWriter.Write();
            Power.CpuPower.Initialise();
            if (InterruptStartup.Available)
                Cpus.StartOthers();
            if (InterruptStartup.Available)
                Cpus.PrepareRestarts();
            Topology.Finalise();
            Topology.WriteReport();
            HomeNodes.Initialise();                            // before the first process has a home (#103)
            ProcessReaper.Start();     // a thread: placing one needs the topology (#115)
            TableCharge.Initialise();
            PhysicalMemory.ReclaimBootloaderMemory();
            PhysicalMemory.WriteReport();
            HomeNodes.WriteReport();
            Hardware.HardwareRegistry.ReserveHalPorts();       // before any process may carve hardware (#54)
            Hardware.FirmwareConsole.Reserve();                // the firmware's console UART stays the kernel's (#55)
            Hardware.Iommus.Start();                           // before any process may have a device do DMA (#73)
            TestScenario.RunIfRequested(layout);
            InitProcess.Run(CommandLine.HasToken("dk.test-scenario=devices")
                ? HardwareScenarios.DeviceTestArguments()
                : CommandLine.HasToken("dk.test-scenario=buses")
                ? "bus-tests"
                : CommandLine.HasToken("dk.test-scenario=drivers")
                ? "driver-tests"
                : CommandLine.HasToken("dk.test-scenario=supervision")
                ? "supervision-tests"
                : CommandLine.HasToken("dk.test-scenario=core-loss")
                ? "core-loss"
                : CommandLine.HasToken("dk.test-scenario=log-config")
                ? "log-config-tests"
                : CommandLine.HasToken("dk.test-scenario=debug")
                ? "debug-tests"
                : CommandLine.HasToken("dk.test-scenario=shell")
                ? "shell-tests"
                : CommandLine.HasToken("dk.test-scenario=desktop")
                ? "desktop-tests"
                : CommandLine.HasToken("dk.test-scenario=sharing")
                ? "sharing-tests"
                : CommandLine.HasToken("dk.test-scenario=storage")
                ? "storage-tests"
                : CommandLine.HasToken("dk.test-scenario=volumes")
                ? "volume-tests"
                : CommandLine.HasToken("dk.test-scenario=hot-plug")
                ? "hot-plug-tests"
                : CommandLine.HasToken("dk.test-scenario=file-hot-plug")
                ? "file-hot-plug-tests"
                : CommandLine.HasToken("dk.test-scenario=files")
                ? "file-tests"
                : CommandLine.HasToken("dk.test-scenario=fat")
                ? "fat-tests"
                : CommandLine.HasToken("dk.test-scenario=system")
                ? "system-tests"
                : CommandLine.HasToken("dk.test-scenario=network")
                ? "network-tests"
                : CommandLine.HasToken("dk.test-scenario=network-stack")
                ? "network-stack-tests"
                : CommandLine.HasToken("dk.test-scenario=network-app")
                ? "network-app-tests"
                : CommandLine.HasToken("dk.test-scenario=network-speed")
                ? "network-speed-tests"
                : InitProcess.ArgumentsFor(CommandLine.HasToken("dk.test-scenario=init-crash"), CommandLine.HasToken("dk.test-scenario=name"),
                    CommandLine.HasToken("dk.test-scenario=subsystems")));
            KernelStop.Succeed();
        }
    }
}
