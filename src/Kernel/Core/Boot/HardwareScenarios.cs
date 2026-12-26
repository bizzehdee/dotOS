using DotKernel.Abi;
using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotKernel.Core.Hardware;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// The hardware calls' scenarios (#54). <c>hardware</c>: kernel-tests gets the hardware root and the PCI configuration
    /// window (ECAM, from the ACPI MCFG or the device tree's <c>pci-host-ecam-generic</c> node), and drives QEMU's
    /// <c>edu</c> device through it: MMIO, an MSI and DMA. <c>user-ioports</c> (x64): it opens the CMOS ports and reads one,
    /// then a second process that reads a port it was never given must be killed by the fault.
    /// </summary>
    internal static unsafe class HardwareScenarios
    {
        private const uint McfgSignature = 0x4746_434D;     // "MCFG"
        private const int McfgFirstEntry = 44;              // after the header and 8 reserved bytes

        [KernelAllocates]
        public static void Hardware()
        {
            HalCpu.EnableInterrupts();
            if (!TryFindEcam(out var ecam))
                KernelStop.Fail("hardware: no PCI configuration window (MCFG or pci-host-ecam-generic)");
            KernelLog.Write("hardware: ECAM at ");
            KernelLog.WriteHex(ecam, 16);
            KernelLog.WriteLine();
            var arguments = stackalloc byte[64];
            var length = Append(arguments, 0, "hardware ");
            length = AppendHex(arguments, length, ecam);
            length = Append(arguments, length, " ");
            length = AppendHex(arguments, length, HardwareRegistry.FirstKernelMmio);
            length = Append(arguments, length, HalIrq.HasMsi ? " msi" : " no-msi");
            KernelLog.WriteLine(HalIrq.HasMsi ? "hardware: MSIs available" : "hardware: no MSIs on this interrupt controller");
            Run(arguments, length, "hardware");
            KernelLog.WriteLine("hardware: kernel-tests drove the device and ended cleanly");

            // Registers mapped through a capability that is then closed: a thread still reading them must fault.
            length = Append(arguments, 0, "hardware-withdrawn ");
            length = AppendHex(arguments, length, ecam);
            MustFault(arguments, length, "hardware", "hardware: a thread reading registers whose capability was closed was killed by the fault");
            KernelStop.Succeed();
        }

        /// <summary>What a device behind an IOMMU reaches (#73): kernel-tests has edu try memory that is not its driver's.</summary>
        [KernelAllocates]
        public static void Dma()
        {
            HalCpu.EnableInterrupts();
            if (!TryFindEcam(out var ecam))
                KernelStop.Fail("dma: no PCI configuration window (MCFG or pci-host-ecam-generic)");
            var arguments = stackalloc byte[32];
            var length = Append(arguments, 0, "dma ");
            length = AppendHex(arguments, length, ecam);
            Run(arguments, length, "dma");
            KernelLog.WriteLine("dma: the device reached its driver's memory only");
            KernelStop.Succeed();
        }

        /// <summary>
        /// The driver SDK (#53): kernel-tests started as Init is, with the initrd and the hardware root, plays the Device
        /// subsystem and starts the safe edu-driver with edu's capabilities alone (tests/UserPrograms/KernelTests/DriverSdkTests.cs).
        /// </summary>
        [KernelAllocates]
        public static void DriverSdk()
        {
            HalCpu.EnableInterrupts();
            if (!TryFindEcam(out var ecam))
                KernelStop.Fail("driver-sdk: no PCI configuration window (MCFG or pci-host-ecam-generic)");
            var arguments = stackalloc byte[64];
            var length = Append(arguments, 0, "driver-sdk ");
            length = AppendHex(arguments, length, ecam);
            length = Append(arguments, length, HalIrq.HasMsi ? " msi" : " no-msi");
            if (!UserProgram.RunWithInitrd("kernel-tests", arguments, length, out var exit, out var error))
                Fail("driver-sdk", error);
            if (exit.End != ProcessEnd.Exited || exit.Code != 0)
                KernelStop.Fail("kernel-tests failed");
            KernelLog.WriteLine("driver-sdk: a safe driver drove edu through the driver SDK");
            KernelStop.Succeed();
        }

        [KernelAllocates]
        public static void IoPorts()
        {
            HalCpu.EnableInterrupts();
            var arguments = stackalloc byte[32];
            Run(arguments, Append(arguments, 0, "ioports"), "user-ioports");

            // A port it was never given, and ports whose capability is closed while a thread reads them: each read must kill
            // the process with a protection fault.
            MustFault(arguments, Append(arguments, 0, "ioports-denied"), "user-ioports",
                "user-ioports: a process reading a port it was never given was killed by the fault");
            MustFault(arguments, Append(arguments, 0, "ioports-withdrawn"), "user-ioports",
                "user-ioports: a thread reading ports whose capability was closed was killed by the fault");
            KernelStop.Succeed();
        }

        [KernelAllocates]
        private static void MustFault(byte* arguments, int length, string scenario, string success)
        {
            if (!UserProgram.Start("kernel-tests", arguments, length, HardwareRoot.Get(), Rights.Manage | Rights.Duplicate, 0, out var process, out var thread, out var error))
                Fail(scenario, error);
            var exit = UserProgram.Wait(process, thread);
            if (exit.End != ProcessEnd.Faulted)
                KernelStop.Fail("kernel-tests ended without the fault it needed");
            KernelLog.WriteLine(success);
        }

        [KernelAllocates]
        private static void Run(byte* arguments, int length, string scenario)
        {
            if (!UserProgram.Start("kernel-tests", arguments, length, HardwareRoot.Get(), Rights.Manage | Rights.Duplicate, 0, out var process, out var thread, out var error))
                Fail(scenario, error);
            var exit = UserProgram.Wait(process, thread);
            if (exit.End != ProcessEnd.Exited || exit.Code != 0)
                KernelStop.Fail("kernel-tests failed");
        }

        /// <summary>
        /// Init's argument for the <c>devices</c> scenario (#51): <c>device-tests &lt;ecam&gt;</c>, the configuration window in
        /// 16 hex digits, for device-tests to find edu with; just <c>device-tests</c> without one.
        /// </summary>
        [KernelAllocates]
        public static string DeviceTestArguments()
        {
            const string prefix = "device-tests";
            if (!TryFindEcam(out var ecam))
                return prefix;
            var chars = new char[prefix.Length + 17];
            for (var i = 0; i < prefix.Length; i++)
                chars[i] = prefix[i];
            chars[prefix.Length] = ' ';
            for (var i = 0; i < 16; i++)
            {
                var digit = (int)((ecam >> (60 - 4 * i)) & 0xF);
                chars[prefix.Length + 1 + i] = (char)(digit < 10 ? '0' + digit : 'a' + digit - 10);
            }

            return new string(chars);
        }

        // ECAM for bus 0: the MCFG's first entry, or the device tree's generic host bridge.
        private static bool TryFindEcam(out ulong ecam)
        {
            ecam = 0;
            if (FirmwareTables.TryOpenAcpi(out var tables, out _) && tables.TryFind(McfgSignature, out var mcfg, out var length)
                && length >= McfgFirstEntry + 16)
            {
                var entry = mcfg + McfgFirstEntry;
                var startBus = entry[10];
                ecam = *(ulong*)entry - ((ulong)startBus << 20);
                return ecam != 0;
            }

            if (FirmwareTables.TryOpenDeviceTree(out var tree)
                && tree.TryFindCompatible("pci-host-ecam-generic", out var node, out var addressCells, out var sizeCells)
                && tree.TryReadReg(node, 0, addressCells, sizeCells, out var address, out _))
            {
                ecam = address;
                return true;
            }

            return false;
        }

        private static int Append(byte* buffer, int at, string text)
        {
            for (var i = 0; i < text.Length; i++)
                buffer[at++] = (byte)text[i];
            return at;
        }

        private static int AppendHex(byte* buffer, int at, ulong value)
        {
            for (var shift = 60; shift >= 0; shift -= 4)
            {
                var digit = (int)((value >> shift) & 0xF);
                buffer[at++] = (byte)(digit < 10 ? '0' + digit : 'a' + digit - 10);
            }

            return at;
        }

        private static void Fail(string scenario, ElfLoadError error)
        {
            KernelLog.Write(scenario);
            KernelLog.Write(": kernel-tests could not load: ");
            KernelLog.WriteLine(ElfLoadErrors.Describe(error));
            KernelStop.Fail("kernel-tests failed");
        }
    }
}
