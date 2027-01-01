using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>
    /// The supervision tests (#58, the supervision scenario). Init ends each subsystem as a crash would and checks it came back,
    /// through a capability it made before the end, so clients need do nothing:
    /// - Name registers and looks up;
    /// - Input takes a subscription and a key, and Console, which subscribes again by itself, turns typed keys into a line;
    /// - Console writes and reads a line;
    /// - Time has UTC again from the clock drivers Device reloaded;
    /// - Device runs the platform's drivers again;
    /// - ApiNative starts an app;
    /// - Permissions (#213) lets an app have what the owner does, and no more;
    /// - ACPI, where the machine has it, loads the firmware's tables again (#62).
    /// Neither ApiNative's app starts nor Init's restarts may cost a capability for good (#152).
    /// Then: Time ended until it is given up on, with the others still working, and started again; crash-app restarted
    /// until ApiNative gives up; crash-app-plain not restarted. The core-loss scenario ends Process instead.
    /// </summary>
    internal static class SupervisionTests
    {
        private const ulong NameBadge = 6;
        private const ulong WaitNanoseconds = 30_000_000_000;
        private const int MaxKills = 10;
        private const int AppStarts = 64;           // each leaked at least 5 of ApiNative's 256 capabilities (#152)
        private const ulong ReadyBit = 1;
        private const ulong AppEnded = 1;
        private const ulong LostSupervisorBadge = 98;   // one no component has
        private const int LostSupervisors = 40;

        public static bool Run(ProcessServiceProxy process, Supervised name, Supervised api, Supervised permissions, Supervised input, Supervised time, Supervised console,
            Supervised device, Supervised acpi, Endpoint nameEndpoint, Endpoint apiEndpoint, Endpoint permissionsEndpoint, Endpoint inputEndpoint, Endpoint timeEndpoint, Endpoint consoleEndpoint,
            Endpoint deviceEndpoint, Endpoint acpiEndpoint, Endpoint processEndpoint)
        {
            // Every capability is made now, before any subsystem ends.
            var names = new NameServiceProxy(nameEndpoint.ForSending(NameBadge, out _));
            var source = new InputProxy(inputEndpoint.ForSending(ServiceRoles.Source, out _));
            var subscriber = new InputProxy(inputEndpoint.ForSending(ServiceRoles.Subscriber, out _));
            var clock = new TimeProxy(timeEndpoint.ForSending(0, out _));
            var terminal = new ConsoleProxy(consoleEndpoint.ForSending(0, out _));
            var devices = new DeviceManagerProxy(deviceEndpoint.ForSending(ServiceRoles.Admin, out _));
            var apps = new NativeApiProxy(apiEndpoint.ForSending(INativeApi.InitBadge, out _));
            var owner = new PermissionsProxy(permissionsEndpoint.ForSending(IPermissions.OwnerBadge, out _));
            var service = Endpoint.Create(out _);
            var firmware = new AcpiProxy(acpiEndpoint.ForSending(IAcpi.InitBadge, out _));

            var ok = Check(Restarted(name, () => names.Register("test.supervision", service.ForSending(0, out _)) == Status.Ok
                && names.Lookup("test.supervision", out _) == Status.Ok), "Name", "registers and looks up");
            ok &= Check(Restarted(input, () => KeyArrives(source, subscriber)), "Input", "takes a subscription and a key");
            ok &= Check(Eventually(() => LineArrives(terminal, source)), "Console after Input's restart", "turns typed keys into a line");
            ok &= Check(Restarted(console, () => terminal.Write("supervision: written after Console's restart\n") == Status.Ok
                && LineArrives(terminal, source)), "Console", "writes and reads a line");
            ok &= Check(Restarted(time, () => clock.UtcNow(out _) == Status.Ok), "Time", "has UTC again from the clock drivers");
            ok &= Check(Restarted(device, () => Running(devices, "pci")), "Device", "runs the platform's drivers again");
            ok &= Check(Restarted(api, () => Program.RunApp(apps, "greeter-app", out var code) && code == 0), "ApiNative", "starts an app");
            ok &= Check(Restarted(permissions, () => HasTime(owner, apps, PermissionState.NotDecided, true)) && HasTime(owner, apps, PermissionState.Refused, false)
                && HasTime(owner, apps, PermissionState.NotDecided, true), "Permissions", "lets an app have what the owner does");

            // Not on a machine without ACPI tables (#62).
            if (acpi != null)
            {
                ok &= Check(Restarted(acpi, () => firmware.Summary(out var found, out _) == Status.Ok && found > 0), "ACPI", "loads the firmware's tables again");
                ok &= RestartsWithoutLeaks(acpi);
                ok &= Check(Eventually(() => SleepIsForPower(acpiEndpoint)), "ACPI", "tells Power, and nobody else, about sleep");
                ok &= Check(FirmwareOnlyReports(deviceEndpoint), "Device", "lets ACPI's capability report devices and nothing else");
            }

            ok &= Check(StartsWithoutLeaks(apps), "ApiNative", "starts one app after another without keeping capabilities");
            // Each has restarted once already, so what a first restart makes and keeps is there; Time goes last, for its give-up.
            ok &= RestartsWithoutLeaks(input) & RestartsWithoutLeaks(console) & RestartsWithoutLeaks(device) & RestartsWithoutLeaks(api) & RestartsWithoutLeaks(permissions)
                & RestartsWithoutLeaks(time);

            ok &= Check(LeavesNoPlacesTaken(process, processEndpoint), "Process", "has room again after a supervisor's programs were ended");
            ok &= Check(EndsWhatHangs(process), "Init", "ends a service that does not stop");
            ok &= ServicesSurviveAHog(process, device, console, devices, terminal, source);
            ok &= GiveUp(time, source, subscriber, clock);
            ok &= Program.RunApp(apps, "crash-app", out var crashed) && crashed == ChildProcess.KilledExitCode;
            ok &= Program.RunApp(apps, "crash-app-plain", out var plain) && plain == ChildProcess.KilledExitCode;
            Debug.Print(ok ? "supervision: passed" : "supervision: failed");
            return ok;
        }

        // The app ends with 0 only when it has Time.
        private static bool HasTime(PermissionsProxy owner, NativeApiProxy apps, PermissionState state, bool isExpected) =>
            owner.Decide("policy-app", AppPermissions.Time, string.Empty, state) == Status.Ok && Program.RunApp(apps, "policy-app", out var code) && code == 0 == isExpected;

        // A program that serves nobody takes no notice of being stopped (#79).
        private static bool EndsWhatHangs(ProcessServiceProxy process)
        {
            const ulong patience = 1_000_000_000;
            var endpoint = Endpoint.Create(out var status);
            var hanging = status == Status.Ok ? Program.StartServer(process, "closing-app", endpoint) : null;
            if (hanging == null)
                return false;
            var watched = Supervised.Watch("hanging", process, hanging, _ => false);
            return !watched.Stop(endpoint, patience) && Eventually(() => watched.HasEnded);
        }

        // Power's badge gets the states and may run the methods around them, and nothing that is Init's (#68). Neither sleeps the machine.
        private static bool SleepIsForPower(Endpoint acpiEndpoint)
        {
            const byte saveToMemory = 3;
            const byte powerOff = 5;
            const byte none = 6;
            const ulong nobody = 3;
            var power = acpiEndpoint.ForSending(IAcpi.PowerBadge, out _);
            var other = acpiEndpoint.ForSending(nobody, out _);
            var asPower = new AcpiProxy(power);
            var asOther = new AcpiProxy(other);
            // arm64's tables have no sleep states: PSCI does it there.
            var offered = Platform.Architecture == "x64" ? Status.Ok : Status.NotFound;
            var ok = asPower.SleepType(powerOff, out _, out _) == offered
                && asPower.PrepareForSleep(saveToMemory) == offered
                && asPower.Woke(saveToMemory) == offered
                && asPower.SleepType(none, out _, out _) == Status.InvalidArgument
                && asPower.UseDevices(other) == Status.MissingRights
                && asOther.SleepType(powerOff, out _, out _) == Status.MissingRights
                && asOther.PrepareForSleep(powerOff) == Status.MissingRights
                && asOther.Woke(powerOff) == Status.MissingRights;
            power.Close();
            other.Close();
            return ok;
        }

        // What a capability like ACPI's can do with Device (#65): a node of its own, and nothing with anyone else's.
        private static bool FirmwareOnlyReports(Endpoint deviceEndpoint)
        {
            var caller = deviceEndpoint.ForSending(ServiceRoles.Firmware, out var made);
            if (made != Status.Ok)
                return false;
            var devices = new DeviceManagerProxy(caller);
            var ok = devices.OpenSession("edu-driver.0", out _) == Status.MissingRights
                && devices.List(0, out _, out _, out _, out _) == Status.MissingRights
                && devices.NodeAt(0, out _, out _, out _, out _, out _) == Status.MissingRights
                && devices.Unload("pci") == Status.MissingRights
                && devices.BeginNode("acpi:TEST0001", 0, out _) == Status.MissingRights
                && devices.ReportChild(1, "acpi:TEST0001", out _) == Status.InvalidArgument
                && devices.ReportChild(0, "acpi:TEST0001\nacpi-path:test", out var node) == Status.Ok
                && devices.ReportChild(0, "acpi:TEST0001\nacpi-path:test", out node) == Status.Ok      // again, as it was never finished
                // Of capabilities it may add only what a driver asks the firmware with (#67).
                && devices.AddResource(node, new Capability(caller.Handle), ResourceKind.Mmio, 0) == Status.MissingRights
                // An interface of a USB device is only a bus driver's to give (#82).
                && devices.AddResource(node, new Capability(caller.Handle), ResourceKind.UsbInterface, 0) == Status.MissingRights
                && devices.AddResource(node, new Capability(caller.Handle), ResourceKind.FirmwareObjects, 0) == Status.Ok
                && devices.CommitChild(node) == Status.Ok
                && devices.ReportChild(0, "acpi:TEST0001\nacpi-path:test", out _) == Status.AlreadyExists
                && devices.RouteInterrupt(node, 0, 16, true, true) == Status.InvalidArgument
                // Its events (#66) are for its own devices, and go by their names.
                && devices.NotifyDevice("acpi-path:test", 0x80) == Status.Ok
                && devices.NotifyDevice("bus:boot-clock", 0x80) == Status.NotFound
                && devices.CheckSlot("bus:boot-clock", 0, 0) == Status.NotFound
                && devices.OpenConfiguration(node, 0, out _) == Status.MissingRights
                && Eject(devices, "bus:boot-clock") == Status.NotFound
                && Eject(devices, "acpi-path:test") == Status.Ok
                && devices.NotifyDevice("acpi-path:test", 0x80) == Status.NotFound;
            caller.Close();
            var admin = deviceEndpoint.ForSending(ServiceRoles.Admin, out made);
            ok &= made == Status.Ok && new DeviceManagerProxy(admin).NotifyDevice("acpi-path:test", 0x80) == Status.MissingRights;
            admin.Close();
            return ok;
        }

        // Ok once Device says that nobody has it any more.
        private static Status Eject(DeviceManagerProxy devices, string name)
        {
            const ulong timeout = 20_000_000_000;
            var done = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            var theirs = done.ForSignalling(out status);
            if (status == Status.Ok)
                status = devices.EjectDevice(name, false, theirs);
            theirs.Close();
            if (status == Status.Ok)
                status = done.Wait(timeout, out var answer) != Status.Ok ? Status.TimedOut : answer == IDeviceManager.EjectedBit ? Status.Ok : Status.InvalidArgument;
            done.Close();
            return status;
        }

        /// <summary>The core-loss scenario: Process ends, and Init's watcher ends Init with the core-loss code.</summary>
        public static void LoseProcess(Supervised process)
        {
            Debug.Print("supervision: ending process");
            process.Kill();
            while (true)
                Thread.Sleep(1000);
        }

        // A supervisor that ends again and again with programs that run, have ended or were never run (#168): nobody asks how those ended, and
        // Process has room for 64.
        private static bool LeavesNoPlacesTaken(ProcessServiceProxy process, Endpoint processEndpoint)
        {
            var supervisor = new ProcessServiceProxy(processEndpoint.ForSending(LostSupervisorBadge, out _));
            for (var i = 0; i < LostSupervisors; i++)
            {
                var ended = Notification.Create(out var status);
                var signaller = status == Status.Ok ? ended.ForSignalling(out status) : default;
                ulong spawn = 0;
                if (status == Status.Ok)
                    status = supervisor.Prepare("hello-app", string.Empty, 0, 0, 0, 0, 1, string.Empty, out spawn);
                if (status == Status.Ok)
                    status = supervisor.Run(spawn, signaller, out _);
                for (var j = 0; status == Status.Ok && j < 2; j++)
                    status = supervisor.Prepare("hello-app", string.Empty, 0, 0, 0, 0, 1, string.Empty, out _);
                // Every other time it has ended before its supervisor is.
                while (status == Status.Ok && i % 2 == 0 && ended.Wait(out var bits) == Status.Ok && (bits & ReadyBit) == 0)
                {
                }

                signaller.Close();
                ended.Close();
                if (status != Status.Ok || process.EndAllOf(LostSupervisorBadge, out _) != Status.Ok)
                {
                    Debug.Print("supervision: after " + i + " supervisors: " + ((ulong)status).ToString());
                    return false;
                }
            }

            return true;
        }

        // A program that takes all the memory it can get, and goes on trying (#257): what is set aside for the services, and the headroom, are out of its reach.
        private static bool ServicesSurviveAHog(ProcessServiceProxy process, Supervised device, Supervised console, DeviceManagerProxy devices, ConsoleProxy terminal, InputProxy source)
        {
            const ulong everything = 768UL * 1024 * 1024;        // more than is free on the tests' machine
            const ulong capabilities = 1024;                    // so that it is memory that it runs out of
            var full = Notification.Create(out var status);
            var ended = Notification.Create(out var made);
            ulong spawn = 0, hog = 0;
            if (status == Status.Ok && made == Status.Ok)
                status = process.Prepare("subsystem-tests", "hog", everything, 0, 0, capabilities, 1, string.Empty, out spawn);
            if (status == Status.Ok)
                status = process.Grant(spawn, new Capability(full.ForSignalling(out _).Handle), Rights.Signal);
            if (status == Status.Ok)
                status = process.Run(spawn, ended.ForSignalling(out _), out hog);
            var ok = Check(status == Status.Ok && full.Wait(WaitNanoseconds, out _) == Status.Ok, "A hog", "took all the memory it could get");
            ok &= Check(Restarted(device, () => Running(devices, "pci")), "Device beside a hog", "runs the platform's drivers again");
            ok &= Check(Restarted(console, () => LineArrives(terminal, source)), "Console beside a hog", "writes and reads a line");
            ok &= Check(ended.Poll(out var bits) != Status.Ok || (bits & AppEnded) == 0, "The hog", "was refused memory, and not ended");
            process.Kill(hog);
            full.Close();
            ended.Close();
            return ok;
        }

        // Time is ended until its supervisor gives up; the others keep working; then it is started again.
        private static bool GiveUp(Supervised time, InputProxy source, InputProxy subscriber, TimeProxy clock)
        {
            for (var i = 0; i < MaxKills && !time.Failed; i++)
            {
                var before = time.Restarts;
                time.Kill();
                var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
                while (!time.Failed && time.Restarts == before && Clock.MonotonicNanoseconds < deadline)
                    Thread.Sleep(10);
            }

            var ok = Check(time.Failed, "Time", "was given up on after repeated crashes");
            ok &= Check(KeyArrives(source, subscriber), "Input with Time given up on", "still works");
            ok &= Check(time.Revive() && Eventually(() => clock.UtcNow(out _) == Status.Ok), "Time", "was started again after it was given up on");
            return ok;
        }

        // More starts than ApiNative's quota has room for if each one keeps what it sent (#152).
        private static bool StartsWithoutLeaks(NativeApiProxy apps)
        {
            for (var i = 0; i < AppStarts; i++)
            {
                if (!Program.RunApp(apps, "greeter-app", out var code) || code != 0)
                {
                    Debug.Print("supervision: app start " + i.ToString() + " failed");
                    return false;
                }
            }

            return true;
        }

        // Init holds as many capabilities after the restart, and what follows it, as before (#152).
        private static bool RestartsWithoutLeaks(Supervised watched)
        {
            var before = CapabilitiesHeld();
            var restarted = Restarted(watched, () => CapabilitiesHeld() <= before);
            if (!restarted)
                Debug.Print("supervision: Init holds " + CapabilitiesHeld().ToString() + " capabilities, and held " + before.ToString());
            return Check(restarted, "Restarting " + watched.Name, "leaves Init no extra capabilities");
        }

        private static ulong CapabilitiesHeld() => CurrentProcess.CapabilitiesHeld(out var count) == Status.Ok ? count : ulong.MaxValue;

        // Ends the subsystem, waits for its restart, then for the check to pass.
        internal static bool Restarted(Supervised watched, Func<bool> works)
        {
            if (watched == null)
                return false;
            var before = watched.Restarts;
            if (watched.Kill() != Status.Ok)
                return false;
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (watched.Restarts == before && !watched.Failed && Clock.MonotonicNanoseconds < deadline)
                Thread.Sleep(10);
            return watched.Restarts > before && Eventually(works);
        }

        private static bool KeyArrives(InputProxy source, InputProxy subscriber)
        {
            var ready = Notification.Create(out var made);
            if (made != Status.Ok || subscriber.Subscribe(ready.ForSignalling(out _), out var subscription) != Status.Ok)
                return false;
            source.Key(KeyCode.A, true);
            source.Key(KeyCode.A, false);
            var found = false;
            var deadline = Clock.MonotonicNanoseconds + 2_000_000_000;
            while (!found && Clock.MonotonicNanoseconds < deadline)
            {
                if (subscriber.Next(subscription, out var kind, out var code, out _, out _, out _, out _, out _) == Status.Ok)
                    found = kind == InputEventKind.KeyDown && code == KeyCode.A;
                else
                    Thread.Sleep(10);
            }

            subscriber.Unsubscribe(subscription);
            ready.Close();
            return found;
        }

        // Console's foreground session gets "dk" from keys typed into Input.
        private static bool LineArrives(ConsoleProxy terminal, InputProxy source)
        {
            var ready = Notification.Create(out var made);
            if (made != Status.Ok || terminal.Open(ready.ForSignalling(out _), out var session) != Status.Ok)
                return false;
            foreach (var key in new[] { KeyCode.D, KeyCode.K, KeyCode.Enter })
            {
                source.Key(key, true);
                source.Key(key, false);
            }

            var line = string.Empty;
            var deadline = Clock.MonotonicNanoseconds + 2_000_000_000;
            while (Clock.MonotonicNanoseconds < deadline && terminal.Read(session, out line) != Status.Ok)
                ready.Wait(100_000_000, out _);
            terminal.Close(session);
            ready.Close();
            return line == "dk";
        }

        private static bool Running(DeviceManagerProxy devices, string driver)
        {
            for (uint i = 0; devices.List(i, out var name, out _, out var running, out var count) == Status.Ok; i++)
            {
                if (name == driver)
                    return running && count >= 1;
            }

            return false;
        }

        private static bool Eventually(Func<bool> condition)
        {
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (Clock.MonotonicNanoseconds < deadline)
            {
                if (condition())
                    return true;
                Thread.Sleep(50);
            }

            return false;
        }

        private static bool Check(bool condition, string what, string works)
        {
            Debug.Print("supervision: " + what + (condition ? " " + works : ": failed, expected that it " + works));
            return condition;
        }
    }
}
