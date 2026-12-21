using DotKernel.Abi;
using DotKernel.Hardware;
using DotKernel.Ipc;
using DotKernel.User.Runtime;
using DotKernel.Processes;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// The driver SDK (#53): kernel-tests plays the Device subsystem. Started the way Init is (initial handle 3 the initrd,
    /// 4 the hardware root), with <c>driver-sdk &lt;ecam&gt; msi|no-msi</c>, it finds edu, carves its configuration page,
    /// its BAR0 and a DeviceGrant of 4 DMA pages and 1 MSI (and on x64 the CMOS ports), and starts the safe edu-driver
    /// from the initrd with just those. It runs edu-driver once to drive the device, which must exit 0, then once for each
    /// bad access, which must end it with the runtime's failure code.
    /// </summary>
    internal static unsafe class DriverSdkTests
    {
        private const string Driver = "drivers/edu-driver/driver.elf";
        private const ulong BusPages = 256;
        private const ulong EduBarPages = 256;
        private const ulong GrantPages = 4;
        private const ulong GrantMsis = 1;
        private const ulong FailureExitCode = 255;
        private const Rights RegisterRights = Rights.Read | Rights.Write;

        public static int Run(string[] args)
        {
            if (args.Length != 3 || !HardwareTests.TryHex(args[1], out var ecam))
                return Kernel.Check(false, "driver-sdk: bad arguments") ? 0 : 1;
            var initrd = new MemoryObject(Kernel.InitialHandle(3));
            var root = Kernel.InitialHandle(4);
            var archive = ProgramArchive.Open(initrd, out var opened);
            if (!Kernel.Check(opened == Status.Ok, "driver-sdk: the initrd could not be opened")
                || !Kernel.Check(archive.Contains(Driver), "driver-sdk: no edu-driver package in the initrd")
                || !TryFindEdu(root, ecam, out var function, out var requesterId, out var bar))
                return 1;

            var ok = Start("drive " + args[2], function, bar, requesterId, root, 0);
            ok &= Start("outside", function, bar, requesterId, root, FailureExitCode);
            ok &= Start("misaligned", function, bar, requesterId, root, FailureExitCode);
            if (Kernel.Call(SyscallNumber.HardwareCreate, out var probe, root, (ulong)HardwareKind.IoPorts, 0x70, 2, 0) == Status.Ok)
            {
                Kernel.Call(SyscallNumber.CapClose, out _, probe);
                ok &= Start("port-outside", function, bar, requesterId, root, FailureExitCode);
            }

            if (ok)
                Debug.Print("driver-sdk: edu-driver drove edu, and every bad access ended it");
            return ok ? 0 : 1;

            bool Start(string arguments, ulong functionPage, ulong barAddress, uint rid, ulong hardwareRoot, ulong expected) =>
                RunDriver(archive, arguments, functionPage, barAddress, rid, hardwareRoot, expected);
        }

        // Carves everything for one run, starts edu-driver with it, and closes the parent's copies once it has ended.
        private static bool RunDriver(ProgramArchive archive, string arguments, ulong function, ulong bar, uint requesterId, ulong root, ulong expected)
        {
            var ok = Kernel.Check(Carve(root, HardwareKind.Mmio, function, 1, 0, out var config) == Status.Ok, "driver-sdk: edu's configuration page could not be carved");
            ok &= Kernel.Check(Carve(root, HardwareKind.Mmio, bar, EduBarPages, 0, out var registers) == Status.Ok, "driver-sdk: edu's BAR0 could not be carved");
            ok &= Kernel.Check(Carve(root, HardwareKind.Device, requesterId, GrantPages, GrantMsis, out var grant) == Status.Ok, "driver-sdk: no DeviceGrant for edu");
            var ports = Carve(root, HardwareKind.IoPorts, 0x70, 2, 0, out var cmos) == Status.Ok ? cmos : 0;
            if (!ok)
                return false;

            var options = new ProgramOptions { Arguments = arguments };
            options.Grant(new MmioRegion(config), RegisterRights);
            options.Grant(new MmioRegion(registers), RegisterRights);
            options.Grant(new DeviceGrant(grant), Rights.Manage);
            if (ports != 0)
                options.Grant(new IoPortRange(ports), RegisterRights);
            ok = Kernel.Check(archive.Start(Driver, options, out var child, out _) == Status.Ok, "driver-sdk: edu-driver could not start");
            ulong code = 0;
            ok = ok && Kernel.Check(child.Wait(out code) == Status.Ok, "driver-sdk: edu-driver could not be waited for");
            if (ok && code != expected)
            {
                Kernel.PrintHex("driver-sdk: edu-driver " + arguments + " exited with", code);
                ok = false;
            }

            foreach (var handle in new[] { config, registers, grant, ports })
            {
                if (handle != 0)
                    Kernel.Call(SyscallNumber.CapClose, out _, handle);
            }

            return ok;
        }

        // edu on bus 0: its function's configuration page, requester id and BAR0, read through a short-lived mapping.
        private static bool TryFindEdu(ulong root, ulong ecam, out ulong function, out uint requesterId, out ulong bar)
        {
            function = 0;
            requesterId = 0;
            bar = 0;
            if (!Kernel.Check(Carve(root, HardwareKind.Mmio, ecam, BusPages, 0, out var bus) == Status.Ok, "driver-sdk: the configuration window could not be carved"))
                return false;
            var address = HardwareTests.MapHere(bus, BusPages);
            var found = false;
            for (ulong slot = 0; address != 0 && !found && slot < 32 * 8; slot++)
            {
                var id = *(uint*)(address + (slot << 12));
                if ((id & 0xFFFF) != 0x1234 || id >> 16 != 0x11E8)
                    continue;
                function = ecam + (slot << 12);
                requesterId = (uint)slot;                    // bus 0: device << 3 | function
                bar = *(uint*)(address + (slot << 12) + 0x10) & ~0xFUL;
                found = true;
            }

            Kernel.Call(SyscallNumber.CapClose, out _, bus);    // unmaps it, freeing the page for the driver's own carving
            return Kernel.Check(found && bar != 0, "driver-sdk: no edu device on bus 0 (QEMU needs -device edu)");
        }

        private static Status Carve(ulong root, HardwareKind kind, ulong a, ulong b, ulong c, out ulong handle) =>
            Kernel.Call(SyscallNumber.HardwareCreate, out handle, root, (ulong)kind, a, b, c);
    }
}
