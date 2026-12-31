using System.Runtime.InteropServices;

namespace DotOS.Abi
{
    /// <summary>What <c>HardwareCreate(root, kind, a, b, c)</c> carves from the hardware root (#54).</summary>
    internal enum HardwareKind : ulong
    {
        None = 0,

        /// <summary>a = physical base (page-aligned), b = pages: an MmioRegion.</summary>
        Mmio = 1,

        /// <summary>a = first port, b = count (x86 only): an IoPortRange.</summary>
        IoPorts = 2,

        /// <summary>a = the line's number, b = trigger (0 edge, 1 level), c = <see cref="IrqCarveFlags"/>: an IrqHandler.</summary>
        Irq = 3,

        /// <summary>
        /// a = the device's PCI requester id, b = DMA pages it may hold at once, c = MSIs it may hold at once (at most
        /// <see cref="DeviceGrantLimits.MaxMsis"/>): a DeviceGrant (#53).
        /// </summary>
        Device = 4,

        /// <summary>
        /// a = 1 for the ACPI tables, 2 for the device tree: a read-only memory object with the kernel's copy (#52), for a
        /// platform driver.
        /// </summary>
        Firmware = 5,

        /// <summary>The serial port the kernel logs to (#149), once: a SerialConsole.</summary>
        Serial = 6,

        /// <summary>A FirmwareRegions (#63): the ACPI subsystem's way to the hardware its firmware's code names.</summary>
        Regions = 7,
    }

    /// <summary>The address spaces of <c>FirmwareRegionAccess</c> (#63), with ACPI's numbers.</summary>
    internal static class FirmwareSpace
    {
        /// <summary>A physical address.</summary>
        public const ulong Memory = 0;

        /// <summary>An x86 I/O port.</summary>
        public const ulong Ports = 1;

        /// <summary>segment &lt;&lt; 28 | bus &lt;&lt; 20 | device &lt;&lt; 15 | function &lt;&lt; 12 | register.</summary>
        public const ulong PciConfig = 2;
    }

    /// <summary>The second argument of <c>FirmwareRegionAccess</c> (#63): the space, how many bytes, and whether to write.</summary>
    internal static class FirmwareAccess
    {
        public const ulong SpaceMask = 0xFF;
        public const int BytesShift = 8;
        public const ulong BytesMask = 0xFF;
        public const ulong Write = 1 << 16;
        public const ulong Known = SpaceMask | BytesMask << BytesShift | Write;
    }

    /// <summary>What <c>FirmwareEvent</c> (#66) does with a FirmwareRegions.</summary>
    internal static class FirmwareEventOperation
    {
        /// <summary>The IrqHandler of the ACPI interrupt, the SCI.</summary>
        public const ulong Interrupt = 1;

        /// <summary>Takes the global lock; <c>WouldBlock</c> while the firmware has it, which is then asked to say when it is free.</summary>
        public const ulong TakeLock = 2;

        /// <summary>Gives the global lock back; the result is 1 when the firmware waits for it and must be told.</summary>
        public const ulong GiveLock = 3;
    }

    /// <summary>The second argument of <c>MachineStop(root, action, sleepType)</c> (#79), which returns only when it is refused.</summary>
    internal static class MachineStopAction
    {
        public const ulong PowerOff = 1;
        public const ulong Restart = 2;

        /// <summary>To memory (#109). Unlike the others it returns: once the machine is awake again.</summary>
        public const ulong Suspend = 3;
    }

    /// <summary>The third argument of <c>MachineCpu(root, cpu, action)</c> (#101), whose result is 1 when the CPU is on after it.</summary>
    internal static class MachineCpuAction
    {
        public const ulong Look = 0;
        public const ulong TakeOffline = 1;
        public const ulong BringBack = 2;
    }

    /// <summary>The third argument of <c>MachineStop</c> (#79): what the firmware's <c>\_S5</c> gives for turning the machine off, which only x86 needs.</summary>
    internal static class MachineSleepType
    {
        /// <summary>The firmware's values are not known.</summary>
        public const ulong None = 0;

        /// <summary>The largest value either register takes.</summary>
        public const ulong Largest = 7;

        private const int ShiftB = 8;
        private const ulong IsKnown = 1 << 16;

        public static ulong Pack(byte a, byte b) => IsKnown | (ulong)b << ShiftB | a;

        public static bool IsValid(ulong packed) => packed == None || packed == Pack(A(packed), B(packed)) && A(packed) <= Largest && B(packed) <= Largest;

        public static byte A(ulong packed) => (byte)packed;

        public static byte B(ulong packed) => (byte)(packed >> ShiftB);
    }

    /// <summary>Bounds on a DeviceGrant (#53).</summary>
    internal static class DeviceGrantLimits
    {
        /// <summary>The events one device has in a GICv3 ITS translation table, the smallest MSI allowance of any controller.</summary>
        public const ulong MaxMsis = 32;
    }

    /// <summary>Flags for <c>MmioMap</c> (#54).</summary>
    internal static class MmioMapFlags
    {
        /// <summary>Write-combining (framebuffers) instead of device memory.</summary>
        public const ulong WriteCombining = 1;
    }

    /// <summary>How a wired line is carved (<see cref="HardwareKind.Irq"/>).</summary>
    public static class IrqCarveFlags
    {
        public const ulong ActiveLow = 1;

        /// <summary>
        /// Others may carve the line too, with the same flags (#65). Level-triggered only: each holder is signalled, and the line
        /// waits for all their acknowledgements.
        /// </summary>
        public const ulong Shared = 2;
    }

    /// <summary>Flags for <c>DmaAlloc</c> (#54).</summary>
    internal static class DmaFlags
    {
        /// <summary>Every page below 4 GiB, for devices with 32-bit DMA addresses.</summary>
        public const ulong Below4GiB = 1;
    }

    /// <summary>The direction of a <c>DmaSync</c> (#54): before the device reads, after it wrote, or both.</summary>
    internal static class DmaDirection
    {
        public const ulong ToDevice = 1;
        public const ulong FromDevice = 2;
    }

    /// <summary>What <c>DmaAlloc</c> writes (#54): the memory object's handle and its first page's physical address.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DmaInfo
    {
        public const int Size = 16;

        public ulong Handle;
        public ulong Physical;
    }

    /// <summary>What <c>MsiConfigure</c> writes (#54): the IrqHandler's handle, and the address and data the device must write.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MsiInfo
    {
        public const int Size = 24;

        public ulong Handle;
        public ulong Address;
        public ulong Data;
    }
}
