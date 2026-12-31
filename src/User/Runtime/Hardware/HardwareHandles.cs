using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Hardware
{
    /// <summary>
    /// A capability to a range of device registers (#53, kernel #54), carved from the hardware root. Map it with
    /// <see cref="RegisterWindow"/>.
    /// </summary>
    public readonly struct MmioRegion
    {
        public MmioRegion(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>Its size in pages, from CapInfo; 0 when the handle names no MMIO region.</summary>
        public ulong Pages => Syscalls.CapInfo(Handle, out var info) == Status.Ok && (ObjectType)(info & 0xFF) == ObjectType.MmioRegion ? info >> 32 : 0;

        public Status Close() => Syscalls.CapClose(Handle);
    }

    /// <summary>A capability to a range of x86 I/O ports (#53, kernel #54), carved from the hardware root.</summary>
    public readonly struct IoPortRange
    {
        public IoPortRange(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>
        /// Its first port and how many it holds, from CapInfo; false when the handle names no port range.
        /// </summary>
        public bool TryDescribe(out ushort first, out uint count)
        {
            first = 0;
            count = 0;
            if (Syscalls.CapInfo(Handle, out var info) != Status.Ok || (ObjectType)(info & 0xFF) != ObjectType.IoPortRange)
                return false;
            first = (ushort)(info >> 32);
            count = (uint)((info >> 48) & 0xFFFF) + 1;
            return true;
        }

        /// <summary>Opens its ports to this process, for as long as this capability stays here.</summary>
        public Status Open() => Syscalls.IoPortGrant(Handle);

        public Status Close() => Syscalls.CapClose(Handle);
    }

    /// <summary>A capability to one interrupt (#53, kernel #36 and #54): a wired line, or an MSI.</summary>
    public readonly struct IrqHandler
    {
        public IrqHandler(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>Signals <paramref name="bits"/> of <paramref name="notification"/> on each interrupt.</summary>
        public Status Bind(Ipc.Notification notification, ulong bits) => Syscalls.IrqBind(Handle, notification.Handle, bits);

        /// <summary>Unmasks a wired line after its device was serviced; nothing for an MSI.</summary>
        public Status Acknowledge() => Syscalls.IrqAck(Handle);

        public Status Close() => Syscalls.CapClose(Handle);
    }

    /// <summary>
    /// A capability to one device's allowance (#53): DMA memory and MSIs for that device, within its limits, without the
    /// hardware root.
    /// </summary>
    public readonly unsafe struct DeviceGrant
    {
        public DeviceGrant(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>A new MSI for the grant's device: its handler, and the address and data the device must write.</summary>
        public Status CreateMsi(out IrqHandler handler, out ulong address, out uint data)
        {
            var info = default(MsiInfo);
            var status = Syscalls.MsiConfigure(Handle, 0, &info);
            handler = new IrqHandler(status == Status.Ok ? info.Handle : 0);
            address = status == Status.Ok ? info.Address : 0;
            data = status == Status.Ok ? (uint)info.Data : 0;
            return status;
        }

        public Status Close() => Syscalls.CapClose(Handle);
    }

    /// <summary>
    /// A capability to the hardware firmware's code names (#63): the kernel checks each access and does it. Nothing is mapped
    /// and no port is opened.
    /// </summary>
    public readonly struct FirmwareRegions
    {
        public FirmwareRegions(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>
        /// Reads or writes <paramref name="bytes"/> (1, 2, 4 or 8, naturally aligned except for ports) at <paramref name="address"/>
        /// in <paramref name="space"/>, ACPI's number for it: 0 memory, 1 I/O ports, 2 PCI configuration space.
        /// <see cref="Status.MissingRights"/>: the kernel refuses it. <see cref="Status.InvalidAddress"/>: no device answers.
        /// </summary>
        public Status Access(byte space, ulong address, int bytes, bool write, ref ulong value)
        {
            var status = Syscalls.FirmwareRegionAccess(Handle, space | ((ulong)bytes << FirmwareAccess.BytesShift) | (write ? FirmwareAccess.Write : 0),
                address, value, out var result);
            if (status == Status.Ok && !write)
                value = result;
            return status;
        }

        /// <summary>The ACPI interrupt (#66); <see cref="Status.NotImplemented"/> on a machine without one.</summary>
        public Status Interrupt(out IrqHandler handler)
        {
            var status = Syscalls.FirmwareEvent(Handle, FirmwareEventOperation.Interrupt, out var handle);
            handler = new IrqHandler(status == Status.Ok ? handle : 0);
            return status;
        }

        /// <summary>
        /// Tries to take the lock shared with the firmware (#66): <see cref="Status.WouldBlock"/> while the firmware has it,
        /// <see cref="Status.NotImplemented"/> on a machine without one.
        /// </summary>
        public Status TryTakeLock() => Syscalls.FirmwareEvent(Handle, FirmwareEventOperation.TakeLock, out _);

        /// <summary>Gives it back; <paramref name="isAwaited"/> when the firmware must be told.</summary>
        public Status GiveLock(out bool isAwaited)
        {
            var status = Syscalls.FirmwareEvent(Handle, FirmwareEventOperation.GiveLock, out var awaited);
            isAwaited = status == Status.Ok && awaited != 0;
            return status;
        }

        public Status Close() => Syscalls.CapClose(Handle);
    }

    /// <summary>
    /// The hardware root (#54, #52): what Device carves every device's resources from. Each call checks the carving
    /// against the memory map, the kernel's own devices and earlier carvings (HardwareRegistry), and gives the reason when
    /// it refuses.
    /// </summary>
    public readonly struct HardwareRoot
    {
        public HardwareRoot(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        public Status CarveMmio(ulong physicalBase, ulong pages, out MmioRegion region)
        {
            var status = Syscalls.HardwareCreate(Handle, HardwareKind.Mmio, physicalBase, pages, 0, out var handle);
            region = new MmioRegion(status == Status.Ok ? handle : 0);
            return status;
        }

        public Status CarvePorts(ulong first, ulong count, out IoPortRange range)
        {
            var status = Syscalls.HardwareCreate(Handle, HardwareKind.IoPorts, first, count, 0, out var handle);
            range = new IoPortRange(status == Status.Ok ? handle : 0);
            return status;
        }

        /// <summary>
        /// A wired line: <paramref name="level"/> for level-triggered, <paramref name="flags"/> of <see cref="IrqCarveFlags"/>. A
        /// shared one can be carved again as long as every carving is shared (#65).
        /// </summary>
        public Status CarveIrq(uint line, bool level, ulong flags, out IrqHandler handler)
        {
            var status = Syscalls.HardwareCreate(Handle, HardwareKind.Irq, line, level ? 1UL : 0, flags, out var handle);
            handler = new IrqHandler(status == Status.Ok ? handle : 0);
            return status;
        }

        public Status CarveGrant(uint requesterId, ulong dmaPages, ulong msis, out DeviceGrant grant)
        {
            var status = Syscalls.HardwareCreate(Handle, HardwareKind.Device, requesterId, dmaPages, msis, out var handle);
            grant = new DeviceGrant(status == Status.Ok ? handle : 0);
            return status;
        }

        /// <summary>Restarts the machine at once (#79), whatever still runs; returns only when it is refused.</summary>
        public Status RestartMachine() => Syscalls.MachineStop(Handle, MachineStopAction.Restart, MachineSleepType.None);

        /// <summary>Turns the machine off at once (#79), as <see cref="RestartMachine"/>, without the firmware's values for it: enough on arm64 and riscv64.</summary>
        public Status TurnMachineOff() => Syscalls.MachineStop(Handle, MachineStopAction.PowerOff, MachineSleepType.None);

        /// <summary>The same with what the firmware's <c>\_S5</c> gives, which x86 needs.</summary>
        public Status TurnMachineOff(byte sleepTypeA, byte sleepTypeB) =>
            Syscalls.MachineStop(Handle, MachineStopAction.PowerOff, MachineSleepType.Pack(sleepTypeA, sleepTypeB));

        /// <summary>
        /// Suspends the machine to memory (#109), with what the firmware's <c>\_S3</c> gives, and returns once it is awake again. Every driver has to be done
        /// with its device before, and every CPU but the one that booted has to be off: <see cref="Status.WouldBlock"/> otherwise.
        /// </summary>
        public Status SuspendMachine(byte sleepTypeA, byte sleepTypeB) =>
            Syscalls.MachineStop(Handle, MachineStopAction.Suspend, MachineSleepType.Pack(sleepTypeA, sleepTypeB));

        /// <summary>Stops a CPU (#101) or starts it again, and says whether it is on after that.</summary>
        public Status ChangeCpu(uint cpu, bool isOn, out bool isOnline)
        {
            var status = Syscalls.MachineCpu(Handle, cpu, isOn ? MachineCpuAction.BringBack : MachineCpuAction.TakeOffline, out var after);
            isOnline = after != 0;
            return status;
        }

        /// <summary>How the CPUs weigh speed against energy (#102).</summary>
        public Status UsePowerProfile(PowerProfile profile) => Syscalls.MachinePower(Handle, (ulong)profile);

        /// <summary><see cref="Status.NotFound"/> past the last CPU.</summary>
        public Status LookAtCpu(uint cpu, out bool isOnline)
        {
            var status = Syscalls.MachineCpu(Handle, cpu, MachineCpuAction.Look, out var now);
            isOnline = now != 0;
            return status;
        }

        /// <summary>The serial port the kernel logs to (#149); given out once.</summary>
        public Status CarveSerial(out SerialConsole console)
        {
            var status = Syscalls.HardwareCreate(Handle, HardwareKind.Serial, 0, 0, 0, out var handle);
            console = new SerialConsole(status == Status.Ok ? handle : 0);
            return status;
        }

        /// <summary>Access to what the firmware's code names (#63), for the ACPI subsystem.</summary>
        public Status CarveRegions(out FirmwareRegions regions)
        {
            var status = Syscalls.HardwareCreate(Handle, HardwareKind.Regions, 0, 0, 0, out var handle);
            regions = new FirmwareRegions(status == Status.Ok ? handle : 0);
            return status;
        }

        /// <summary>The kernel's read-only copy of the ACPI tables (<paramref name="deviceTree"/> false) or the device tree.</summary>
        public Status CopyFirmware(bool deviceTree, out Ipc.MemoryObject copy) => CopyFirmware(deviceTree ? 2UL : 1UL, out copy);

        /// <summary>The kernel's read-only copy of firmware data: 1 the ACPI tables, 2 the device tree, 3 the framebuffer's description (#55).</summary>
        public Status CopyFirmware(ulong which, out Ipc.MemoryObject copy)
        {
            var status = Syscalls.HardwareCreate(Handle, HardwareKind.Firmware, which, 0, 0, out var handle);
            copy = new Ipc.MemoryObject(status == Status.Ok ? handle : 0);
            return status;
        }
    }
}
