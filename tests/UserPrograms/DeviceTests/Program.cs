using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Tests.Shared;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.DeviceTests
{
    /// <summary>
    /// The Device subsystem's tests (#51). Initial handles from Init: 3 Device (source and admin), 4 Device (no role), 5 the
    /// hardware root. Argument: the PCI configuration window's address, in hex. As a test bus it finds edu and reports it
    /// with its configuration page, BAR0 and a DeviceGrant, and reports a node no driver matches; as a client it opens
    /// sessions to the device edu-driver publishes, then has it crash, reloaded, removed and unloaded.
    /// </summary>
    internal static unsafe class Program
    {
        private const string Device = "edu-driver.0";
        private const ulong BusPages = 256;
        private const ulong EduBarPages = 256;
        private const ulong GrantPages = 4;
        private const ulong GrantMsis = 1;
        // Generous: a restart or reload waits out the old instance's end and a back-off, and the full suite runs many machines.
        private const ulong WaitNanoseconds = 30_000_000_000;

        // Device stops an instance 30 s after its last device went (#57); this allows for a loaded machine.
        private const ulong IdleStopNanoseconds = 60_000_000_000;

        private static int Main(string[] args)
        {
            var device = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant)));
            if (args.Length == 1 && args[0] == "pointer")
                return PointerWatch.Run();
            if (args.Length == 1 && args[0] == "drivers")
                return DriverChecks.Run(device);
            if (args.Length == 1 && args[0] == "sharing")
                return SharingChecks.Devices(device);
            if (args.Length == 1 && args[0] == "storage")
                return StorageChecks.Run(device);
            if (args.Length == 1 && args[0] == "network")
                return NetChecks.Run(device);
            if (args.Length == 1 && args[0] == "first")
                return SharingChecks.First(device);
            if (args.Length == 1 && args[0] == "second")
                return SharingChecks.Second(device, new Notification(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var plain = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            if (args.Length == 1 && args[0] == "bus")
                return Buses(device);
            var root = InitialHandles.Get(InitialHandles.FirstGrant + 2);
            if (args.Length != 1 || !TryHex(args[0], out var ecam))
                return Fail("bad arguments");

            var ok = Report(device, root, ecam, out var node);
            ok &= Check(device.BeginNode("pci:dead:beef", 0, out var stray) == Status.Ok && device.CommitNode(stray) == Status.Ok, "a node no driver matches was refused");

            // A session: the driver reaches edu, and each session has a badge of its own.
            ok &= Check(TryOpen(device, out var first), "edu-driver never published edu");
            ok &= Check(first != null && first.Factorial(5, out var result) == Status.Ok && result == 120, "edu's factorial through the session was wrong");
            ok &= Check(TryOpen(device, out var second) && first.Session(out var a) == Status.Ok && second.Session(out var b) == Status.Ok && a != b && a != 0,
                "two sessions did not have badges of their own");
            ok &= Check(Running(device, "edu-driver", out var devices) && devices == 1, "List did not show edu-driver running with one device");
            ok &= Check(Indexed(device, "test-driver") && !Indexed(device, "fixture-tampered") && !Indexed(device, "fixture-abi") && !Indexed(device, "fixture-arch"),
                "the index was not as expected");
            if (ok)
                Debug.Print("edu-driver drove edu through Device, with a session per client");

            // A crash: Device restarts the driver and gives it edu again; a new session works.
            ok &= Check(first.Crash() != Status.Ok, "a call that crashed the driver succeeded");
            ok &= Check(TryWorking(device, out var afterCrash), "the driver did not come back after its crash");
            if (ok)
                Debug.Print("Device restarted edu-driver after it crashed and gave it edu again");

            // The driver alone can receive on its control endpoint (#141): when its capability goes the endpoint closes, which
            // ends the driver, and Device starts another. A call from Device in that moment then fails instead of hanging.
            // It may end before it can reply.
            ok &= Check(afterCrash != null && afterCrash.CloseControl() is Status.Ok or Status.PeerDied, "edu-driver could not close its control endpoint");
            ok &= Check(afterCrash == null || Eventually(() => afterCrash.Factorial(3, out _) != Status.Ok), "edu-driver's control endpoint stayed open without it");
            ok &= Check(TryWorking(device, out var afterClose), "the driver did not come back after its control endpoint closed");
            if (ok)
                Debug.Print("edu-driver's control endpoint closed with its own capability");

            // Reload: the old session ends, a new one works.
            // Reload is queued: the old instance serves until it ends, so wait for its session to stop working first.
            ok &= Check(device.Reload("edu-driver") == Status.Ok, "Reload was refused");
            ok &= Check(afterClose == null || Eventually(() => afterClose.Factorial(3, out _) != Status.Ok), "the old instance outlived Reload");
            ok &= Check(TryWorking(device, out var reloaded), "the driver did not come back after Reload");
            if (ok)
                Debug.Print("Reload ended edu-driver and gave a new instance edu again");

            // A device its driver refused once is offered to it again by the next Reload (#153).
            ok &= Check(reloaded != null && reloaded.RefuseNext() == Status.Ok, "edu-driver could not be told to refuse edu");
            ok &= Check(device.Reload("edu-driver") == Status.Ok, "the Reload that refuses edu was refused");
            ok &= Check(reloaded == null || Eventually(() => reloaded.Factorial(3, out _) != Status.Ok), "the instance before the refusal outlived Reload");
            ok &= Check(device.Reload("edu-driver") == Status.Ok, "the Reload after the refusal was refused");
            ok &= Check(TryWorking(device, out reloaded), "edu-driver was not offered edu again after refusing it once");
            if (ok)
                Debug.Print("Reload offered edu-driver the device it had refused");

            // Removing the node: the driver is told, its endpoint closes, its capabilities for edu are revoked.
            ok &= Check(device.RemoveNode(node, false) == Status.Ok, "RemoveNode was refused");
            ok &= Check(Eventually(() => !Running(device, "edu-driver", out var left) || left == 0), "edu-driver kept edu after the node went");
            ok &= Check(reloaded == null || Eventually(() => reloaded.Factorial(3, out _) != Status.Ok), "a session reached edu after the node went");
            ok &= Check(Eventually(() => device.OpenSession(Device, out _) == Status.NotFound), "a removed device could still be opened");
            if (ok)
                Debug.Print("removing the node took edu away from edu-driver and its clients");

            // Hot-plug (#57): edu comes and goes while the system runs, by surprise and in order.
            ok &= HotPlug(device, root, ecam);

            // Unload, and what a caller without the admin role may not do.
            ok &= Check(device.Unload("edu-driver") == Status.Ok && Eventually(() => !Running(device, "edu-driver", out _)), "Unload did not end edu-driver");
            ok &= Check(plain.Load("edu-driver") == Status.MissingRights && plain.BeginNode("pci:1234:11e8", 0, out _) == Status.MissingRights,
                "a caller without the role loaded a driver or reported a node");
            ok &= Check(device.Load("no-such-driver") == Status.NotFound, "an unknown driver was loaded");
            if (ok)
                Debug.Print("Unload ended edu-driver, and Device refused callers without the role");

            Debug.Print(ok ? "passed" : "failed");
            CurrentProcess.Exit(ok ? 0 : 1);
            return 1;
        }

        // #57: edu reported again, then removed by surprise with a session open (the session's calls end with
        // DeviceRemoved), reported once more and removed in order; then edu-driver, left with no devices, stops by itself.
        private static bool HotPlug(DeviceManagerProxy device, ulong root, ulong ecam)
        {
            var ok = Report(device, root, ecam, out var surprising);
            ok &= Check(TryWorking(device, out var session), "edu-driver did not take edu back when it was reported again");
            ok &= Check(device.RemoveNode(surprising, true) == Status.Ok, "a surprise RemoveNode was refused");
            ok &= Check(session == null || Eventually(() => session.Factorial(3, out _) == Status.DeviceRemoved), "a session's call did not end with DeviceRemoved after a surprise removal");
            // The session ends before Device has finished removing the node (#143): wait for its name to go too.
            ok &= Check(Eventually(() => device.OpenSession(Device, out _) == Status.NotFound), "the surprise-removed device could still be opened");
            if (ok)
                Debug.Print("a surprise removal ended edu's session with DeviceRemoved");

            ok &= Report(device, root, ecam, out var orderly);
            ok &= Check(TryWorking(device, out var second), "edu-driver did not take edu back the third time");
            ok &= Check(device.RemoveNode(orderly, false) == Status.Ok, "an orderly RemoveNode was refused");
            ok &= Check(second == null || Eventually(() => second.Factorial(3, out _) == Status.DeviceRemoved), "a session's call did not end with DeviceRemoved after an orderly removal");
            ok &= Check(Eventually(() => device.OpenSession(Device, out _) == Status.NotFound), "the removed device could still be opened");
            if (ok)
                Debug.Print("an orderly removal ended edu's session with DeviceRemoved");

            var deadline = Clock.MonotonicNanoseconds + IdleStopNanoseconds;
            var stopped = false;
            while (!stopped && Clock.MonotonicNanoseconds < deadline)
            {
                stopped = !Running(device, "edu-driver", out _);
                if (!stopped)
                    Thread.Sleep(250);
            }

            ok &= Check(stopped, "edu-driver kept running with no devices");
            if (ok)
                Debug.Print("edu-driver stopped once it had no devices");
            return ok;
        }

        // #52: no test bus. The platform driver, then Pci, reported edu; edu-driver drives it, and a session reaches it.
        private static int Buses(DeviceManagerProxy device)
        {
            var ok = Check(TryOpen(device, out var session), "edu-driver never published edu found through the buses");
            ok &= Check(session != null && session.Factorial(5, out var result) == Status.Ok && result == 120, "edu's factorial through the session was wrong");
            ok &= Check(Running(device, "pci", out var hosts) && hosts >= 1, "pci is not running with a host bridge");
            // Its host bridge comes back to a reloaded pci, which finds edu again (#156).
            ok &= Check(device.Reload("pci") == Status.Ok, "the Reload of pci was refused");
            ok &= Check(session == null || Eventually(() => session.Factorial(3, out _) != Status.Ok), "edu outlived the reload of its bus");
            ok &= Check(TryWorking(device, out _), "edu did not come back with a reloaded pci");
            Debug.Print(ok ? "edu-driver drove edu, found through the platform driver and pci" : "failed");
            CurrentProcess.Exit(ok ? 0 : 1);
            return 1;
        }

        // The test bus: edu found on bus 0, then reported with its configuration page, BAR0 and grant.
        private static bool Report(DeviceManagerProxy device, ulong root, ulong ecam, out ulong node)
        {
            node = 0;
            if (Syscalls.HardwareCreate(root, HardwareKind.Mmio, ecam, BusPages, 0, out var bus) != Status.Ok)
                return Fail("the configuration window could not be carved") == 0;
            var window = PageHeap.Reserve(BusPages);
            if (Syscalls.MmioMap(bus, window, 0) != Status.Ok)
                return Fail("the configuration window could not be mapped") == 0;
            ulong function = 0, bar = 0;
            uint requester = 0;
            for (ulong slot = 0; slot < 32 * 8 && function == 0; slot++)
            {
                var id = *(uint*)(window + (slot << 12));
                if ((id & 0xFFFF) == 0x1234 && id >> 16 == 0x11E8)
                {
                    function = ecam + (slot << 12);
                    requester = (uint)slot;
                    bar = *(uint*)(window + (slot << 12) + 0x10) & ~0xFUL;
                }
            }

            Syscalls.CapClose(bus);
            if (function == 0 || bar == 0)
                return Fail("no edu device on bus 0 (QEMU needs -device edu)") == 0;

            var ok = Check(device.BeginNode("pci:1234:11e8\npci-class:00:ff:00", 0, out node) == Status.Ok, "BeginNode was refused");
            ok &= Give(device, node, root, HardwareKind.Mmio, function, 1, 0, ResourceKind.PciConfig);
            ok &= Give(device, node, root, HardwareKind.Mmio, bar, EduBarPages, 0, ResourceKind.Mmio);
            ok &= Give(device, node, root, HardwareKind.Device, requester, GrantPages, GrantMsis, ResourceKind.Grant);
            ok &= Check(device.CommitNode(node) == Status.Ok, "CommitNode was refused");
            return ok;
        }

        private static bool Give(DeviceManagerProxy device, ulong node, ulong root, HardwareKind kind, ulong a, ulong b, ulong c, ResourceKind resource)
        {
            // IPC gives Device a copy derived from this capability; closing ours leaves the copy, so once Device takes the
            // device back the carving is free again (#57: edu is reported more than once).
            var carved = Syscalls.HardwareCreate(root, kind, a, b, c, out var handle);
            var given = carved == Status.Ok ? device.AddResource(node, new Capability(handle), resource, 0) : carved;
            if (carved == Status.Ok)
                Syscalls.CapClose(handle);
            return Check(given == Status.Ok, "resource " + ((ulong)resource).ToString() + " could not be carved (" + ((ulong)carved).ToString()
                + ") or given to Device (" + ((ulong)given).ToString() + ")");
        }

        private static bool TryOpen(DeviceManagerProxy device, out EduDeviceProxy session)
        {
            session = null;
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (Clock.MonotonicNanoseconds < deadline)
            {
                var status = device.OpenSession(Device, out var endpoint);
                if (status == Status.Ok)
                {
                    session = new EduDeviceProxy(endpoint);
                    return true;
                }

                Thread.Sleep(20);
            }

            return false;
        }

        // A session whose calls reach edu, once the driver is back.
        private static bool TryWorking(DeviceManagerProxy device, out EduDeviceProxy session)
        {
            session = null;
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (Clock.MonotonicNanoseconds < deadline)
            {
                var opened = TryOpen(device, out session);
                uint result = 0;
                var called = opened ? session.Factorial(4, out result) : Status.NotFound;
                if (opened && called == Status.Ok && result == 24)
                    return true;
                Thread.Sleep(50);
            }

            return false;
        }

        internal static bool Eventually(System.Func<bool> condition)
        {
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (Clock.MonotonicNanoseconds < deadline)
            {
                if (condition())
                    return true;
                Thread.Sleep(20);
            }

            return false;
        }

        internal static bool Running(DeviceManagerProxy device, string name, out uint devices)
        {
            devices = 0;
            for (uint i = 0; device.List(i, out var driver, out _, out var running, out var count) == Status.Ok; i++)
            {
                if (driver == name)
                {
                    devices = count;
                    return running;
                }
            }

            return false;
        }

        private static bool Indexed(DeviceManagerProxy device, string name)
        {
            for (uint i = 0; device.List(i, out var driver, out _, out _, out _) == Status.Ok; i++)
            {
                if (driver == name)
                    return true;
            }

            return false;
        }

        private static bool TryHex(string text, out ulong value)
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

        internal static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print("" + failure);
            return condition;
        }

        private static int Fail(string reason)
        {
            Debug.Print("" + reason);
            return 1;
        }
    }
}
