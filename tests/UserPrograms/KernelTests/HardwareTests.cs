using System.Threading;
using DotOS.Abi;
using Thread = DotOS.User.Runtime.Thread;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// The hardware calls (#54) against QEMU's <c>edu</c> PCI device (hw/misc/edu.c), with the hardware root as initial
    /// handle 3. Arguments: <c>hardware &lt;ecam&gt; &lt;kernel mmio&gt; msi|no-msi</c>. The test carves and maps bus 0 of the
    /// configuration window, finds edu, enables it, carves and maps its BAR0, and checks its id, liveness and factorial registers; takes an MSI, writes it into edu's MSI capability and receives an interrupt; has edu copy a pattern
    /// through DMA and back; and checks every refusal.
    /// </summary>
    internal static unsafe class HardwareTests
    {
        private const ushort EduVendor = 0x1234;
        private const ushort EduDevice = 0x11E8;
        private const ulong PageBytes = 4096;
        internal const ulong BusPages = 256;                 // 32 devices x 8 functions x 4 KiB
        internal const ulong EduBarPages = 256;              // 1 MiB
        private const ulong ReadWrite = (ulong)(Rights.Read | Rights.Write);
        internal const ulong EduBuffer = 0x40000;            // edu's DMA buffer, in its own address space
        // edu runs a DMA on a timer 100 ms of QEMU's virtual clock after the command, and reading its registers while the
        // timer is pending keeps it from firing (seen on QEMU 10.2): so look only every 300 ms, at most ten times.
        private const int DmaLooks = 10;
        private const int FactorialLooks = 1000;
        private const ulong DmaLookMilliseconds = 300;

        public static int Run(string[] args)
        {
            if (args.Length != 4 || !TryHex(args[1], out var ecam) || !TryHex(args[2], out var kernelMmio))
                return Kernel.Check(false, "hardware: bad arguments") ? 0 : 1;
            var expectMsi = args[3] == "msi";
            var root = Kernel.InitialHandle(3);

            var ok = Kernel.Check(Carve(root, HardwareKind.Mmio, ecam, BusPages, 0, out var configRegion) == Status.Ok, "hardware: the configuration window could not be carved");
            var config = MapHere(configRegion, BusPages);
            ok &= Kernel.Check(config != 0, "hardware: the configuration window could not be mapped");
            if (!ok || !TryFindEdu(config, out var function, out var deviceId))
                return Kernel.Check(false, "hardware: no edu device on bus 0 (QEMU needs -device edu)") ? 0 : 1;

            // Memory space and bus mastering on, then its registers.
            Write32(function + 4, Read32(function + 4) | 0x6);
            var bar = Read32(function + 0x10) & ~0xFUL;
            ok &= Kernel.Check(bar != 0, "hardware: edu's BAR0 was never assigned");
            ok &= Kernel.Check(Carve(root, HardwareKind.Mmio, bar, EduBarPages, 0, out var eduRegion) == Status.Ok, "hardware: edu's BAR0 could not be carved");
            var edu = MapHere(eduRegion, EduBarPages);
            ok &= Kernel.Check(edu != 0, "hardware: edu's BAR0 could not be mapped");
            if (!ok)
                return 1;

            var id = Read32(edu);
            if (!Kernel.Check((id & 0xFF) == 0xED, "hardware: edu's id register is wrong"))
            {
                ok = false;
                Kernel.PrintHex("hardware: edu id", id);
            }

            Write32(edu + 0x04, 0x1234_5678);
            ok &= Kernel.Check(Read32(edu + 0x04) == ~0x1234_5678u, "hardware: edu's liveness register did not invert");

            // The factorial unit works in a thread of its own. Its status bit 0 is meant to stay set until the result is in
            // 0x08, but on QEMU 10.2.1 it cleared first in 198 of 200 tries, the result following within 20 ms: so wait for
            // the result itself.
            Write32(edu + 0x08, 5);
            for (var i = 0; i < FactorialLooks && Read32(edu + 0x08) != 120; i++)
                Thread.Sleep(1);
            var factorial = Read32(edu + 0x08);
            if (!Kernel.Check(factorial == 120, "hardware: edu's factorial of 5 is not 120"))
            {
                ok = false;
                Kernel.PrintHex("hardware: edu factorial", factorial);
                Kernel.PrintHex("hardware: edu status", Read32(edu + 0x20));
            }

            Debug.Print("hardware: edu found, its registers mapped and working");

            // A call that takes a pointer takes none to registers: the kernel reaches only memory (#258).
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.DebugPrint, out _, edu, 4) == Status.InvalidAddress, "hardware: the kernel read a device's registers as a pointer");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.QuotaGet, out _, 0, edu) == Status.InvalidAddress, "hardware: the kernel wrote to a device's registers as a pointer");

            ok &= expectMsi ? Interrupts(root, function, edu, deviceId) : NoMsi(root);
            ok &= Dma(root, edu);
            ok &= Regions(root, ecam, deviceId, bar, kernelMmio);
            ok &= Refusals(root, bar, kernelMmio, eduRegion);
            if (ok)
                Debug.Print("hardware: MMIO, interrupts, DMA and every refusal checked");
            return ok ? 0 : 1;
        }

        // An MSI written into edu's MSI capability, bound to a notification, raised by edu and received.
        private static bool Interrupts(ulong root, ulong function, ulong edu, ulong deviceId)
        {
            var info = default(MsiInfo);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.MsiConfigure, out _, root, deviceId, (ulong)&info) == Status.Ok, "hardware: MsiConfigure failed");
            var capability = FindCapability(function, 0x05);
            ok &= Kernel.Check(capability != 0, "hardware: edu has no MSI capability");
            if (!ok)
                return false;

            var control = Read32(capability) >> 16;
            var is64 = (control & 0x80) != 0;
            Write32(capability + 4, (uint)info.Address);
            if (is64)
                Write32(capability + 8, (uint)(info.Address >> 32));
            Write32(capability + (is64 ? 12UL : 8UL), (uint)info.Data);
            Write32(capability, Read32(capability) | (1u << 16));      // MSI enable, in the control word

            ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotificationCreate, out var notification) == Status.Ok, "hardware: NotificationCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.IrqBind, out _, info.Handle, notification, 0x10) == Status.Ok, "hardware: IrqBind on the MSI failed");
            for (var round = 0; round < 3 && ok; round++)
            {
                Write32(edu + 0x60, 1u << round);               // raise
                ok &= Kernel.Check(Kernel.Call(SyscallNumber.NotifyWait, out var bits, notification) == Status.Ok && (bits & 0x10) != 0,
                    "hardware: the MSI did not arrive");
                ok &= Kernel.Check((Read32(edu + 0x24) & (1u << round)) != 0, "hardware: edu's interrupt status is wrong");
                Write32(edu + 0x64, 1u << round);               // acknowledge at the device
                ok &= Kernel.Check(Kernel.Call(SyscallNumber.IrqAck, out _, info.Handle) == Status.Ok, "hardware: IrqAck on an MSI failed");
            }

            if (ok)
                Debug.Print("hardware: three MSIs from edu arrived as notifications");
            return ok;
        }

        private static bool NoMsi(ulong root)
        {
            var info = default(MsiInfo);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.MsiConfigure, out _, root, 0, (ulong)&info) == Status.NotImplemented,
                "hardware: MsiConfigure gave an MSI where the controller has none");
            if (ok)
                Debug.Print("hardware: no MSIs on this interrupt controller, as expected");
            return ok;
        }

        // A pattern copied into edu's buffer by DMA, then back into a second half of the page, and compared.
        private static bool Dma(ulong root, ulong edu)
        {
            var info = default(DmaInfo);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.DmaAlloc, out _, root, 1, 0, (ulong)&info) == Status.Ok && info.Physical != 0, "hardware: DmaAlloc failed");
            var page = ok ? MapMemory(info.Handle) : 0;
            ok &= Kernel.Check(page != 0, "hardware: the DMA memory could not be mapped");
            if (!ok)
                return false;

            var bytes = (byte*)page;
            for (var i = 0; i < 256; i++)
                bytes[i] = (byte)(i * 7 + 3);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.DmaSync, out _, info.Handle, 0, 256, DmaDirection.ToDevice) == Status.Ok, "hardware: DmaSync to the device failed");
            ok &= RunDma(edu, info.Physical, EduBuffer, 0);
            ok &= RunDma(edu, EduBuffer, info.Physical + 0x800, 2);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.DmaSync, out _, info.Handle, 0x800, 256, DmaDirection.FromDevice) == Status.Ok, "hardware: DmaSync from the device failed");
            for (var i = 0; ok && i < 256; i++)
                ok &= Kernel.Check(bytes[0x800 + i] == (byte)(i * 7 + 3), "hardware: the pattern did not come back through DMA");
            if (ok)
                Debug.Print("hardware: edu copied a pattern through DMA and back");
            return ok;
        }

        // edu's DMA engine: source, destination, count, then the command (bit 0 start, bit 1 device to RAM).
        internal static bool RunDma(ulong edu, ulong source, ulong destination, uint command)
        {
            Write64(edu + 0x80, source);
            Write64(edu + 0x88, destination);
            Write64(edu + 0x90, 256);
            Write64(edu + 0x98, command | 1);
            for (var i = 0; i < DmaLooks; i++)
            {
                Thread.Sleep(DmaLookMilliseconds);
                if ((Read64(edu + 0x98) & 1) == 0)
                    break;
            }

            var finished = Kernel.Check((Read64(edu + 0x98) & 1) == 0, "hardware: edu's DMA never finished");
            if (!finished)
            {
                Kernel.PrintHex("hardware: edu dma command", Read64(edu + 0x98));
                Kernel.PrintHex("hardware: edu dma source", Read64(edu + 0x80));
            }

            return finished;
        }

        // What firmware's code may reach through the kernel (#63), while this test holds the configuration window and edu's registers.
        private static bool Regions(ulong root, ulong ecam, ulong deviceId, ulong bar, ulong kernelMmio)
        {
            const ulong nobody = 0x0B00_0000;       // nothing is there on QEMU's arm64 and riscv64 virt; RAM on x64
            const uint eduId = (uint)EduDevice << 16 | EduVendor;
            var memory = default(DmaInfo);
            Kernel.Call(SyscallNumber.DmaAlloc, out _, root, 1, 0, (ulong)&memory);
            var ok = Kernel.Check(Carve(root, HardwareKind.Regions, 0, 0, 0, out var regions) == Status.Ok, "hardware: no access to regions");
            ok &= Kernel.Check(Region(regions, FirmwareSpace.Memory, memory.Physical, 4, false, 0, out _) == Status.MissingRights, "hardware: a region read RAM");
            ok &= Kernel.Check(kernelMmio == 0 || Region(regions, FirmwareSpace.Memory, kernelMmio, 4, false, 0, out _) == Status.MissingRights, "hardware: a region read the kernel's registers");
            ok &= Kernel.Check(Region(regions, FirmwareSpace.Memory, bar, 4, false, 0, out _) == Status.MissingRights, "hardware: a region read a driver's registers");
            ok &= Kernel.Check(Region(regions, FirmwareSpace.Memory, bar + 2, 4, false, 0, out _) == Status.InvalidArgument, "hardware: a misaligned access was accepted");
            ok &= Kernel.Check(Region(regions, FirmwareSpace.Memory, bar, 3, false, 0, out _) == Status.InvalidArgument, "hardware: an access of 3 bytes was accepted");
            ok &= Kernel.Check(Region(regions, 3, 0, 1, false, 0, out _) == Status.InvalidArgument, "hardware: an unknown space was accepted");
            if (ok)
                Debug.Print("hardware: regions keep firmware's code from RAM, the kernel's registers and a driver's");

            if (Region(regions, FirmwareSpace.Memory, nobody, 4, false, 0, out _) == Status.InvalidAddress
                && Region(regions, FirmwareSpace.Memory, nobody, 2, true, 1, out _) == Status.InvalidAddress)
                Debug.Print("hardware: an address no device answers at gave an error");

            var function = deviceId << 12;
            var found = Region(regions, FirmwareSpace.PciConfig, function, 4, false, 0, out var id);
            if (found == Status.NotFound)
                Debug.Print("hardware: no MCFG, so no PCI configuration regions");
            else
            {
                var shared = Kernel.Check(found == Status.Ok && id == eduId, "hardware: a region did not read edu's configuration");
                shared &= Kernel.Check(Region(regions, FirmwareSpace.PciConfig, function + 0x10, 4, true, 0, out _) == Status.MissingRights, "hardware: a region moved edu's registers");
                shared &= Kernel.Check(Region(regions, FirmwareSpace.PciConfig, function + 0x04, 2, true, 0, out _) == Status.MissingRights, "hardware: a region wrote edu's command register");
                shared &= Kernel.Check(Region(regions, FirmwareSpace.Memory, ecam + function + 0x10, 4, true, 0, out _) == Status.MissingRights, "hardware: a region moved edu's registers by their address");
                shared &= Kernel.Check(Region(regions, FirmwareSpace.Memory, ecam + function, 4, false, 0, out id) == Status.Ok && id == eduId, "hardware: a region did not read edu's configuration by its address");
                // Each access goes through a page mapped for it alone: one left over from the last would give the other's id.
                Region(regions, FirmwareSpace.PciConfig, 0, 4, false, 0, out var bridge);
                var fresh = bridge != eduId;
                for (var i = 0; i < 1000 && fresh; i++)
                    fresh = Region(regions, FirmwareSpace.PciConfig, 0, 4, false, 0, out var first) == Status.Ok && first == bridge
                        && Region(regions, FirmwareSpace.PciConfig, function, 4, false, 0, out var second) == Status.Ok && second == eduId;
                shared &= Kernel.Check(fresh, "hardware: a region read another page than it named");
                Region(regions, FirmwareSpace.PciConfig, function + 0x3C, 1, false, 0, out var line);
                shared &= Kernel.Check(Region(regions, FirmwareSpace.PciConfig, function + 0x3C, 1, true, 0x5A, out _) == Status.Ok
                    && Region(regions, FirmwareSpace.PciConfig, function + 0x3C, 1, false, 0, out var written) == Status.Ok && written == 0x5A,
                    "hardware: a region did not write edu's interrupt line");
                Region(regions, FirmwareSpace.PciConfig, function + 0x3C, 1, true, line, out _);
                shared &= Kernel.Check(Region(regions, FirmwareSpace.PciConfig, 0xFFFFUL << 28, 4, false, 0, out _) == Status.NotFound, "hardware: a region found a PCI segment that does not exist");
                if (shared)
                    Debug.Print("hardware: regions share edu's configuration space but not where it is in memory");
                ok &= shared;
            }

            if (Region(regions, FirmwareSpace.Ports, 0x80, 1, true, 0x63, out _) != Status.NotImplemented)
            {
                var ports = Kernel.Check(Region(regions, FirmwareSpace.Ports, 0x80, 1, true, 0x63, out _) == Status.Ok, "hardware: a region wrote no POST code");
                ports &= Kernel.Check(Region(regions, FirmwareSpace.Ports, 0x64, 1, false, 0, out _) == Status.Ok, "hardware: a region did not read the i8042's status");
                foreach (var port in new ulong[] { 0x00, 0x20, 0x40, 0x70, 0xC0, 0x3F8, 0x4D0, 0xCF8, 0xCFC })
                    ports &= Kernel.Check(Region(regions, FirmwareSpace.Ports, port, 1, false, 0, out _) == Status.MissingRights, "hardware: a region read a port it must not");
                ports &= Kernel.Check(Region(regions, FirmwareSpace.Ports, 0x80, 4, true, 0, out _) == Status.MissingRights, "hardware: a region wrote the DMA page registers");
                if (ports)
                    Debug.Print("hardware: regions reach shared ports but not the kernel's or the legacy DMA's");
                ok &= ports;
            }

            ok &= Events(regions);
            Kernel.Call(SyscallNumber.CapDuplicate, out var reader, regions, (ulong)Rights.Read);
            ok &= Kernel.Check(Event(reader, FirmwareEventOperation.Interrupt, out _) == Status.MissingRights, "hardware: the ACPI interrupt was given without the right");
            ok &= Kernel.Check(Region(reader, FirmwareSpace.Memory, nobody, 4, true, 0, out _) == Status.MissingRights, "hardware: a region was written without the right");
            Kernel.Call(SyscallNumber.CapClose, out _, reader);
            Kernel.Call(SyscallNumber.CapClose, out _, regions);
            Kernel.Call(SyscallNumber.CapClose, out _, memory.Handle);
            return ok;
        }

        // The ACPI interrupt and the lock shared with the firmware (#66): there on x64 only, and the caller names neither.
        private static bool Events(ulong regions)
        {
            var status = Event(regions, FirmwareEventOperation.Interrupt, out var line);
            var ok = Kernel.Check(Event(regions, 0, out _) == Status.InvalidArgument && Event(regions, 4, out _) == Status.InvalidArgument, "hardware: an unknown event call was accepted");
            if (status == Status.NotImplemented)
            {
                ok &= Kernel.Check(Event(regions, FirmwareEventOperation.TakeLock, out _) == Status.NotImplemented, "hardware: a global lock without an ACPI interrupt");
                if (ok)
                    Debug.Print("hardware: no ACPI interrupt here");
                return ok;
            }

            Kernel.Call(SyscallNumber.NotificationCreate, out var notification);
            ok &= Kernel.Check(status == Status.Ok && Kernel.Call(SyscallNumber.IrqBind, out _, line, notification, 1) == Status.Ok, "hardware: the ACPI interrupt cannot be had");
            ok &= Kernel.Check(Event(regions, FirmwareEventOperation.GiveLock, out _) == Status.InvalidArgument, "hardware: a lock was given back that nobody had");
            ok &= Kernel.Check(Event(regions, FirmwareEventOperation.TakeLock, out _) == Status.Ok, "hardware: the global lock could not be taken");
            ok &= Kernel.Check(Event(regions, FirmwareEventOperation.TakeLock, out _) == Status.AlreadyExists, "hardware: the global lock was taken twice");
            ok &= Kernel.Check(Event(regions, FirmwareEventOperation.GiveLock, out var isAwaited) == Status.Ok && isAwaited == 0, "hardware: the global lock could not be given back");
            Kernel.Call(SyscallNumber.CapClose, out _, line);
            Kernel.Call(SyscallNumber.CapClose, out _, notification);
            if (ok)
                Debug.Print("hardware: the ACPI interrupt and the global lock can be had");
            return ok;
        }

        private static Status Event(ulong regions, ulong operation, out ulong result) => Kernel.Call(SyscallNumber.FirmwareEvent, out result, regions, operation);

        private static Status Region(ulong regions, ulong space, ulong address, ulong bytes, bool write, ulong value, out ulong read) =>
            Kernel.Call(SyscallNumber.FirmwareRegionAccess, out read, regions, space | bytes << FirmwareAccess.BytesShift | (write ? FirmwareAccess.Write : 0), address, value);

        // The machine goes on (#79): without the right to carve, and for what makes no sense.
        private static bool StopRefusals(ulong root)
        {
            Kernel.Call(SyscallNumber.CapDuplicate, out var reader, root, (ulong)Rights.Read);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.MachineStop, out _, reader, MachineStopAction.PowerOff, 0) == Status.MissingRights, "hardware: the machine could be stopped without the right");
            Kernel.Call(SyscallNumber.CapClose, out _, reader);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachineStop, out _, 0, MachineStopAction.Restart, 0) == Status.InvalidHandle, "hardware: the machine could be stopped without the root");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachineStop, out _, root, 0, 0) == Status.InvalidArgument, "hardware: the machine was stopped in no way there is");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachineStop, out _, root, MachineStopAction.PowerOff, MachineSleepType.Pack(8, 0)) == Status.InvalidArgument, "hardware: a sleep type that does not fit was taken");
            return ok && CpuRefusals(root) && PowerRefusals(root);
        }

        // As for stopping the machine (#101). What they do is tested by the kernel's own scenario.
        private static bool CpuRefusals(ulong root)
        {
            Kernel.Call(SyscallNumber.CapDuplicate, out var reader, root, (ulong)Rights.Read);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.MachineCpu, out _, reader, 0, MachineCpuAction.Look) == Status.MissingRights, "hardware: a CPU could be asked about without the right");
            Kernel.Call(SyscallNumber.CapClose, out _, reader);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachineCpu, out _, 0, 0, MachineCpuAction.TakeOffline) == Status.InvalidHandle, "hardware: a CPU could be stopped without the root");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachineCpu, out _, root, 0, 3) == Status.InvalidArgument, "hardware: something was done with a CPU that there is not to do");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachineCpu, out _, root, 64, MachineCpuAction.Look) == Status.NotFound
                && Kernel.Call(SyscallNumber.MachineCpu, out _, root, ulong.MaxValue, MachineCpuAction.TakeOffline) == Status.NotFound, "hardware: a CPU that there is not was found");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachineCpu, out var isOnline, root, 0, MachineCpuAction.Look) == Status.Ok && isOnline == 1, "hardware: the first CPU is not on");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachineCpu, out _, root, 0, MachineCpuAction.BringBack) == Status.AlreadyExists, "hardware: a CPU that was on was started");
            return ok;
        }

        // As for stopping the machine (#102).
        private static bool PowerRefusals(ulong root)
        {
            Kernel.Call(SyscallNumber.CapDuplicate, out var reader, root, (ulong)Rights.Read);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.MachinePower, out _, reader, (ulong)PowerProfile.Saver) == Status.MissingRights, "hardware: the power profile could be changed without the right");
            Kernel.Call(SyscallNumber.CapClose, out _, reader);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachinePower, out _, 0, (ulong)PowerProfile.Saver) == Status.InvalidHandle, "hardware: the power profile could be changed without the root");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachinePower, out _, root, 3) == Status.InvalidArgument, "hardware: a power profile that there is not was taken");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MachinePower, out _, root, (ulong)PowerProfile.Performance) == Status.Ok
                && Kernel.Call(SyscallNumber.MachinePower, out _, root, (ulong)PowerProfile.Balanced) == Status.Ok, "hardware: the power profile could not be changed");
            return ok;
        }

        private static bool Refusals(ulong root, ulong bar, ulong kernelMmio, ulong eduRegion)
        {
            var info = default(DmaInfo);
            Kernel.Call(SyscallNumber.DmaAlloc, out _, root, 1, 0, (ulong)&info);
            var ok = Kernel.Check(Carve(root, HardwareKind.Mmio, info.Physical, 1, 0, out _) == Status.MissingRights, "hardware: RAM was carved as MMIO");
            ok &= StopRefusals(root);
            ok &= Kernel.Check(kernelMmio == 0 || Carve(root, HardwareKind.Mmio, kernelMmio, 1, 0, out _) == Status.MissingRights, "hardware: the kernel's own registers were carved");
            ok &= Kernel.Check(Carve(root, HardwareKind.Mmio, bar, 1, 0, out _) == Status.MissingRights, "hardware: a region was carved twice");
            ok &= Kernel.Check(Carve(root, HardwareKind.Mmio, bar + 0x800, 1, 0, out _) == Status.MissingRights, "hardware: a misaligned region was carved");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MmioMap, out _, eduRegion, 0x0000_0000_3000_0000, 2) == Status.InvalidArgument, "hardware: an unknown mapping flag was accepted");
            ok &= Kernel.Check(MapHere(eduRegion, EduBarPages) == 0, "hardware: a region was mapped twice");

            // A mapping lasts while the capability it was made through does: once that is closed, a copy maps the region.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out var copy, eduRegion, ReadWrite) == Status.Ok, "hardware: the region could not be duplicated");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapClose, out _, eduRegion) == Status.Ok, "hardware: the region could not be closed");
            ok &= Kernel.Check(MapHere(copy, EduBarPages) != 0, "hardware: closing the capability a mapping was made through left it mapped");
            Kernel.Call(SyscallNumber.NotificationCreate, out var notRoot);
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.DmaAlloc, out _, notRoot, 1, 0, (ulong)&info) == Status.WrongType, "hardware: DMA memory without the root");
            ok &= Kernel.Check(Carve(notRoot, HardwareKind.Mmio, bar, 1, 0, out _) == Status.WrongType, "hardware: carving without the root");
            Kernel.Call(SyscallNumber.CapDuplicate, out var weakRoot, root, (ulong)Rights.Duplicate);
            ok &= Kernel.Check(Carve(weakRoot, HardwareKind.Mmio, bar, 1, 0, out _) == Status.MissingRights, "hardware: carving with a root lacking Manage");
            if (ok)
                Debug.Print("hardware: RAM, kernel registers, a taken range and carving without the root were all refused");
            if (ok)
                Debug.Print("hardware: closing the capability a mapping was made through unmapped it");
            return ok;
        }

        /// <summary>
        /// <c>hardware-withdrawn &lt;ecam&gt;</c>: a second thread reads edu's id register in a loop, through a mapping made
        /// with a copy of the region's capability, while this one spins; then this one closes the copy. That must take the
        /// registers away on every CPU, so the reader faults and the process is killed. Ending any other way is a failure.
        /// </summary>
        public static int Withdrawn(string[] args)
        {
            if (args.Length != 2 || !TryHex(args[1], out var ecam))
                return Kernel.Check(false, "hardware-withdrawn: bad arguments") ? 0 : 1;
            var root = Kernel.InitialHandle(3);
            if (Carve(root, HardwareKind.Mmio, ecam, BusPages, 0, out var configRegion) != Status.Ok)
                return 1;
            var config = MapHere(configRegion, BusPages);
            if (config == 0 || !TryFindEdu(config, out var function, out _))
                return 1;
            Write32(function + 4, Read32(function + 4) | 0x2);            // memory space
            var bar = Read32(function + 0x10) & ~0xFUL;
            if (Carve(root, HardwareKind.Mmio, bar, EduBarPages, 0, out var region) != Status.Ok
                || Kernel.Call(SyscallNumber.CapDuplicate, out var copy, region, ReadWrite) != Status.Ok)
                return 1;
            s_target = MapHere(copy, EduBarPages);
            if (s_target == 0)
                return 1;

            Thread.Start(ReadForEver);
            while (Volatile.Read(ref s_reads) < Reads)
            {
            }

            Debug.Print("hardware-withdrawn: closing the capability the registers were mapped through");
            Kernel.Call(SyscallNumber.CapClose, out _, copy);
            Thread.Sleep(WithdrawnWaitMilliseconds);
            Debug.Print("hardware-withdrawn: the registers were still reachable");
            return 0;
        }

        private const long Reads = 1000;
        private const ulong WithdrawnWaitMilliseconds = 2000;
        private static ulong s_target;
        private static long s_reads;

        private static void ReadForEver()
        {
            while (true)
            {
                Read32(s_target);
                Volatile.Write(ref s_reads, s_reads + 1);
            }
        }

        internal static Status Carve(ulong root, HardwareKind kind, ulong a, ulong b, ulong c, out ulong handle) =>
            Kernel.Call(SyscallNumber.HardwareCreate, out handle, root, (ulong)kind, a, b, c);

        // The region mapped at fresh addresses in the runtime's window; 0 when the kernel refused.
        internal static ulong MapHere(ulong region, ulong pages)
        {
            var address = PageHeap.Reserve(pages);
            return address != 0 && Kernel.Call(SyscallNumber.MmioMap, out _, region, address, 0) == Status.Ok ? address : 0;
        }

        internal static ulong MapMemory(ulong memory)
        {
            var address = PageHeap.Reserve(1);
            return address != 0 && Kernel.Call(SyscallNumber.MemMap, out _, memory, address, ReadWrite) == Status.Ok ? address : 0;
        }

        internal static bool TryFindEdu(ulong config, out ulong function, out ulong deviceId)
        {
            for (ulong device = 0; device < 32; device++)
            {
                for (ulong fn = 0; fn < 8; fn++)
                {
                    function = config + ((device << 15) | (fn << 12));
                    var id = Read32(function);
                    if ((id & 0xFFFF) == EduVendor && (id >> 16) == EduDevice)
                    {
                        deviceId = (device << 3) | fn;      // bus 0
                        return true;
                    }
                }
            }

            function = 0;
            deviceId = 0;
            return false;
        }

        // The capability with id `wanted` in a function's list, or 0.
        private static ulong FindCapability(ulong function, uint wanted)
        {
            if ((Read32(function + 4) >> 16 & 0x10) == 0)
                return 0;
            var at = Read32(function + 0x34) & 0xFC;
            for (var hops = 0; at != 0 && hops < 48; hops++)
            {
                var header = Read32(function + at);
                if ((header & 0xFF) == wanted)
                    return function + at;
                at = (header >> 8) & 0xFC;
            }

            return 0;
        }

        internal static uint Read32(ulong address) => Volatile.Read(ref *(uint*)address);

        internal static void Write32(ulong address, uint value) => Volatile.Write(ref *(uint*)address, value);

        private static ulong Read64(ulong address) => Volatile.Read(ref *(long*)address) is var v ? (ulong)v : 0;

        private static void Write64(ulong address, ulong value) => Volatile.Write(ref *(long*)address, (long)value);

        internal static bool TryHex(string text, out ulong value)
        {
            value = 0;
            if (text.Length == 0 || text.Length > 16)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                var digit = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : -1;
                if (digit < 0)
                    return false;
                value = (value << 4) | (uint)digit;
            }

            return true;
        }
    }

    /// <summary>
    /// x86 I/O ports (#54), with the hardware root as initial handle 3. <c>ioports</c>: carves the CMOS ports 0x70-0x71,
    /// opens them and reads status register A; carving the kernel's COM1 is refused. <c>ioports-denied</c>: reads port 0x71
    /// without ever opening it, which must fault.
    /// </summary>
    internal static class IoPortTests
    {
        public static int Run()
        {
            var root = Kernel.InitialHandle(3);
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.HardwareCreate, out var range, root, (ulong)HardwareKind.IoPorts, 0x70, 2, 0) == Status.Ok, "ioports: the CMOS ports could not be carved");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.IoPortGrant, out _, range) == Status.Ok, "ioports: IoPortGrant failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.HardwareCreate, out _, root, (ulong)HardwareKind.IoPorts, 0x3F8, 8, 0) == Status.MissingRights, "ioports: the kernel's COM1 was carved");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.HardwareCreate, out _, root, (ulong)HardwareKind.IoPorts, 0x71, 1, 0) == Status.MissingRights, "ioports: a port was carved twice");
            if (!ok)
                return 1;
            Ports.WriteByte(0x70, 0x0A);                    // CMOS status register A
            var status = Ports.ReadByte(0x71);
            Debug.Print(ok ? "ioports: the CMOS ports were opened and read from user mode" : "ioports: failed");
            return status == 0xFF ? 1 : 0;                  // an open port reads the register, never all ones
        }

        public static int Denied()
        {
            Debug.Print("ioports-denied: reading a port that was never opened");
            Ports.ReadByte(0x71);
            return 0;
        }

        /// <summary>
        /// <c>ioports-withdrawn</c>: a second thread reads port 0x71 in a loop, opened through a copy of the range's
        /// capability, while this one spins; then this one closes the copy. That must close the ports on every CPU, so the
        /// reader faults and the process is killed. Ending any other way is a failure.
        /// </summary>
        public static int Withdrawn()
        {
            var root = Kernel.InitialHandle(3);
            if (Kernel.Call(SyscallNumber.HardwareCreate, out var range, root, (ulong)HardwareKind.IoPorts, 0x70, 2, 0) != Status.Ok
                || Kernel.Call(SyscallNumber.CapDuplicate, out var copy, range, (ulong)(Rights.Read | Rights.Write)) != Status.Ok
                || Kernel.Call(SyscallNumber.IoPortGrant, out _, copy) != Status.Ok)
                return 1;

            Thread.Start(ReadForEver);
            while (Volatile.Read(ref s_reads) < Reads)
            {
            }

            Debug.Print("ioports-withdrawn: closing the capability the ports were opened through");
            Kernel.Call(SyscallNumber.CapClose, out _, copy);
            Thread.Sleep(WaitMilliseconds);
            Debug.Print("ioports-withdrawn: the ports were still open");
            return 0;
        }

        private const long Reads = 1000;
        private const ulong WaitMilliseconds = 2000;
        private static long s_reads;

        private static void ReadForEver()
        {
            while (true)
            {
                Ports.ReadByte(0x71);
                Volatile.Write(ref s_reads, s_reads + 1);
            }
        }
    }
}
