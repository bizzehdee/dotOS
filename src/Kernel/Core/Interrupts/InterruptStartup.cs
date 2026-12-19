using System.Runtime.CompilerServices;
using DotKernel.Core.Boot;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Interrupts
{
    // Finds the interrupt controller, the clock and the timer, once the kernel's own page tables are in
    // place (device registers are mapped into the kernel's device window), and reports them. Interrupts
    // stay masked: whoever needs them enables them.
    internal static unsafe class InterruptStartup
    {
        private static PlatformAccess s_platform;

        public static bool Available { get; private set; }

        /// <summary>The firmware tables and device mappings, for HAL calls made after start-up (#25).</summary>
        public static PlatformAccess* Platform => (PlatformAccess*)Unsafe.AsPointer(ref s_platform);

        public static void Initialise()
        {
            var hasAcpi = FirmwareTables.TryOpenAcpi(out var acpi, out _);
            var hasDeviceTree = FirmwareTables.TryOpenDeviceTree(out var deviceTree);
            s_platform = new PlatformAccess(
                hasAcpi, acpi, hasDeviceTree, deviceTree, PhysicalMemory.DirectMapOffset, &KernelAddressSpace.MapDevice,
                &AllocateControllerFrames);
            fixed (PlatformAccess* platform = &s_platform)
                Start(platform);
        }

        /// <summary>The console UART's receive interrupt, for the serial-receive test scenario.</summary>
        public static bool TryStartSerialReceive(out IrqLine line)
        {
            fixed (PlatformAccess* platform = &s_platform)
                return HalPlatform.TryStartSerialReceive(platform, out line);
        }

        // Frames an interrupt controller keeps for good (#54); 0 when no such run is free.
        private static ulong AllocateControllerFrames(ulong count, ulong alignmentFrames) =>
            PhysicalMemory.TryAllocateContiguous(count, alignmentFrames, out var address) ? address.Value : 0;

                private static void Start(PlatformAccess* platform)
        {
            if (!HalIrq.Initialise(platform))
            {
                KernelLog.WriteLine("interrupts: not available");
                return;
            }

            KernelLog.Write("interrupts: ");
            KernelLog.Write(HalIrq.ControllerName);
            KernelLog.Write(", ");
            KernelLog.WriteDecimal(HalIrq.InputCount);
            KernelLog.Write(" inputs");
            if (HalIrq.Notes.Length != 0)
            {
                KernelLog.Write(", ");
                KernelLog.Write(HalIrq.Notes);
            }

            KernelLog.WriteLine();
            if (!HalTimer.Initialise(platform))
            {
                KernelLog.WriteLine("clock: not available");
                return;
            }

            KernelLog.Write("clock: ");
            KernelLog.Write(HalTimer.ClockName);
            KernelLog.Write(" ");
            KernelLog.WriteFrequency(HalTimer.ClockFrequency);
            KernelLog.WriteLine();
            KernelLog.Write("timer: ");
            KernelLog.Write(HalTimer.TimerName);
            KernelLog.Write(" ");
            KernelLog.WriteFrequency(HalTimer.TimerFrequency);
            if (HalTimer.CalibrationSource.Length != 0)
            {
                KernelLog.Write(", calibrated against ");
                KernelLog.Write(HalTimer.CalibrationSource);
            }

            KernelLog.WriteLine();
            if (HalTimer.Warning.Length != 0)
            {
                KernelLog.Write("warning: ");
                KernelLog.WriteLine(HalTimer.Warning);
            }

            Available = true;
        }
    }
}
