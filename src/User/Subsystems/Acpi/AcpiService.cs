#nullable enable
using System;
using DotOS.Abi;
using DotOS.AcpiSubsystem.Aml;
using DotOS.AcpiSubsystem.Devices;
using DotOS.AcpiSubsystem.EmbeddedControl;
using DotOS.AcpiSubsystem.Events;
using DotOS.AcpiSubsystem.Sleep;
using DotOS.Hardware;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.AcpiSubsystem
{
    /// <summary><see cref="IAcpi"/> (#62): takes the tables, then loads and initialises them on a thread with the interpreter's stack, which afterwards reports the devices (#65) and runs the events' methods.</summary>
    internal sealed class AcpiService : IAcpi
    {
        // How often a controller is asked for events that has no interrupt of its own.
        private const ulong PollNanoseconds = 500_000_000;
        private const ulong DevicesBit = 1;
        private const ulong InterruptBit = 2;
        private const ulong RequestBit = 4;

        private static Lock s_lock;

        private readonly FirmwareRegions _regions;
        private readonly Notification _wake;
        private readonly FirmwareRequests _requests;
        private readonly DriverRequests _drivers;
        private volatile SleepStates? _sleep;
        private AcpiHost? _host;
        private Endpoint _deviceManager;
        private bool _given;
        private bool _ready;
        private uint _devices;
        private uint _problems;

        private AcpiService(FirmwareRegions regions, Notification wake, FirmwareRequests requests, DriverRequests drivers)
        {
            _requests = requests;
            _drivers = drivers;
            _regions = regions;
            _wake = wake;
        }

        /// <summary>Null when there is no room for it.</summary>
        /// <param name="drivers">Where the devices' drivers ask (#67).</param>
        public static AcpiService? Create(FirmwareRegions regions, Endpoint drivers)
        {
            var wake = Notification.Create(out var status);
            var requests = status == Status.Ok ? FirmwareRequests.Create(wake, RequestBit) : null;
            var served = requests == null ? null : DriverRequests.Serve(drivers, requests);
            return served == null ? null : new AcpiService(regions, wake, requests!, served);
        }

        public Status UseDevices(Endpoint devices)
        {
            var refused = IpcServer.CallerBadge != IAcpi.InitBadge;
            s_lock.Enter();
            var unused = refused ? devices : _deviceManager;
            if (!refused)
                _deviceManager = devices;
            s_lock.Exit();
            if (unused.IsValid)
                unused.Close();
            if (refused)
                return Status.MissingRights;
            _wake.Signal(DevicesBit);
            return Status.Ok;
        }

        public Status UseTables(MemoryObject tables)
        {
            var refusal = IpcServer.CallerBadge != IAcpi.InitBadge ? Status.MissingRights : _given ? Status.AlreadyExists : Status.Ok;
            var copy = refusal == Status.Ok ? tables.ReadAll(out refusal) : null;
            tables.Close();
            if (copy == null)
                return refusal;
            var reader = AcpiTableReader.Open(copy);
            if (reader == null)
                return Status.InvalidArgument;
            _given = true;
            Thread.Start(() => Load(new FirmwareTables(copy, reader)), AmlLimits.StackBytes);
            return Status.Ok;
        }

        public Status Summary(out uint devices, out uint problems)
        {
            s_lock.Enter();
            var ready = _ready;
            devices = _devices;
            problems = _problems;
            s_lock.Exit();
            return ready ? Status.Ok : Status.WouldBlock;
        }

        public Status SleepType(byte state, out byte typeA, out byte typeB)
        {
            typeA = typeB = 0;
            if (!MaySleep)
                return Status.MissingRights;
            var sleep = _sleep;
            if (sleep == null)
                return Status.WouldBlock;
            var status = sleep.Type(state, out var type);
            typeA = type.A;
            typeB = type.B;
            return status;
        }

        public Status PrepareForSleep(byte state) => MaySleep ? _requests.Ask(() => Prepare(state)) : Status.MissingRights;

        public Status Woke(byte state) => MaySleep ? _requests.Ask(() => WakeUp(state)) : Status.MissingRights;

        private Status Prepare(byte state)
        {
            _host?.Events?.Suspend();
            return _sleep!.Prepare(state);
        }

        // The events first: the firmware's methods may wait for one.
        private Status WakeUp(byte state)
        {
            if (_host?.Events is { } events && !events.TryResume())
                Debug.Print("the firmware did not let go of its hardware after the sleep");
            return _sleep!.Woke(state);
        }

        private static bool MaySleep => IpcServer.CallerBadge is IAcpi.InitBadge or IAcpi.PowerBadge;

        // The DSDT, which decides the integers' size, then the SSDTs, then the PSDTs of old firmware (ACPI 6.x, "Definition Blocks").
        private void Load(FirmwareTables tables)
        {
            var host = new AcpiHost(tables, _regions);
            var interpreter = new AmlInterpreter(host);
            var blocks = new System.Collections.Generic.List<byte[]>();
            var start = Clock.MonotonicNanoseconds;
            foreach (var signature in new[] { "DSDT", "SSDT", "PSDT" })
            {
                for (var i = 0; i < tables.Count; i++)
                {
                    var table = tables.Get(i);
                    if (table == null || !tables.Is(i, signature) || (signature != "DSDT" && interpreter.TableCount == 0))
                        continue;
                    blocks.Add(table);
                    var loaded = interpreter.Load(table);
                    if (loaded.Error != AmlError.None)
                        host.LoadProblem(loaded.Error, loaded.Where.Length == 0 ? signature : loaded.Where);
                    if (signature == "DSDT")
                        break;
                }
            }

            var controller = StartController(tables, host, interpreter, out var number);
            var devices = interpreter.Initialize();
            const ulong nanosecondsPerMillisecond = 1_000_000;
            Debug.Print("loaded " + interpreter.TableCount.ToString() + " tables, " + devices.ToString() + " devices, "
                + host.Problems.ToString() + " problems in " + ((Clock.MonotonicNanoseconds - start) / nanosecondsPerMillisecond).ToString() + " ms");
            _host = host;
            _sleep = new SleepStates(interpreter, blocks, host.Print);
            s_lock.Enter();
            _devices = (uint)devices;
            _problems = (uint)host.Problems;
            _ready = true;
            s_lock.Exit();
            var hardware = FixedHardware.Read(tables.Find("FACP", string.Empty, string.Empty));
            var finder = new DeviceFinder(interpreter, tables.Find("APIC", string.Empty, string.Empty), tables.EcamWindows, Platform.Architecture == "x64", host.Print);
            var router = new NotificationRouter(interpreter, () => WithButtons(finder.Find(), hardware), host.Print);
            var interrupt = StartEvents(hardware, host, interpreter);
            var isPolled = controller != null && !(number is int own && host.Events != null && host.Events.TryAdd(own, controller.Handle));
            _drivers.Use(interpreter, () => router.Found, host.Print);
            _requests.Start();
            HandleEvents(host, router, interrupt, isPolled ? controller : null);
        }

        private void HandleEvents(AcpiHost host, NotificationRouter router, IrqHandler interrupt, ControllerEvents? polled)
        {
            DeviceLink? devices = null;
            while (true)
            {
                var status = polled == null ? _wake.Wait(out var bits) : _wake.Wait(PollNanoseconds, out bits);
                if (status != Status.Ok && status != Status.TimedOut)
                    return;
                if (status == Status.Ok && (bits & InterruptBit) != 0)
                {
                    // Others may be on the line, so it does not wait for the methods.
                    host.Events!.Collect();
                    interrupt.Acknowledge();
                    host.Events.Run();
                }

                // Signalled for each Device that Init names, also one named before the devices were found.
                if (status == Status.Ok && (bits & DevicesBit) != 0 && TakeDevices(host) is DeviceLink link)
                {
                    devices?.Close();
                    devices = link;
                    devices.Report(router.Found);
                }

                if (status == Status.Ok && (bits & RequestBit) != 0)
                    _requests.Run();
                polled?.Handle();
                while (devices != null && TryTakeNotice(host, out var notice))
                    router.Route(notice, devices);
            }
        }

        private static bool TryTakeNotice(AcpiHost host, out Notice notice)
        {
            host.Enter();
            var isTaken = host.Notifications.TryTake(out notice);
            host.Leave();
            return isTaken;
        }

        private DeviceLink? TakeDevices(AcpiHost host)
        {
            s_lock.Enter();
            var devices = _deviceManager;
            _deviceManager = default;
            s_lock.Exit();
            return devices.IsValid ? new DeviceLink(devices, host, _drivers) : null;
        }

        // The buttons that are no devices of the namespace (#66), with the ids of those that are.
        private static System.Collections.Generic.List<FoundDevice> WithButtons(System.Collections.Generic.List<FoundDevice> found, FixedHardware? hardware)
        {
            if (hardware is { HasPowerButton: true })
                found.Add(Button(PowerButton, "PNP0C0C"));
            if (hardware is { HasSleepButton: true })
                found.Add(Button(SleepButton, "PNP0C0E"));
            return found;
        }

        private const string PowerButton = "fixed-power-button";
        private const string SleepButton = "fixed-sleep-button";

        private static FoundDevice Button(string name, string id) =>
            new FoundDevice(name, new System.Collections.Generic.List<string> { id }, null, new Resources()) { Bus = name };

        // The interrupt; not valid on a machine whose events come another way, or do not come.
        private IrqHandler StartEvents(FixedHardware? hardware, AcpiHost host, AmlInterpreter interpreter)
        {
            if (hardware == null)
                return default;
            var status = _regions.Interrupt(out var interrupt);
            if (status != Status.Ok)
            {
                host.Print("no ACPI interrupt: " + ((ulong)status).ToString());
                return default;
            }

            var events = new PlatformEvents(interpreter, host, host.Access, hardware, host.Print)
            {
                Pressed = isPower => host.Notifications.Add(new Notice(null, "acpi-path:" + (isPower ? PowerButton : SleepButton), NotificationRouter.Pressed)),
            };
            if (!events.TryStart())
            {
                host.Print("the firmware does not hand over the ACPI hardware");
                interrupt.Close();
                return default;
            }

            host.Events = events;
            status = interrupt.Bind(_wake, InterruptBit);
            host.Print(status == Status.Ok ? "handles " + events.Count.ToString() + " events of the platform" : "no ACPI interrupt: " + ((ulong)status).ToString());
            return interrupt;
        }

        // Before the devices' own methods run, since they may use the controller. Null when it can give no events.
        private static ControllerEvents? StartController(FirmwareTables tables, AcpiHost host, AmlInterpreter interpreter, out int? number)
        {
            number = null;
            var location = new ControllerFinder(interpreter, host.Print).Find(tables.Find("ECDT", string.Empty, string.Empty));
            if (location == null)
                return null;
            var name = location.Node == null ? "of the ECDT" : location.Node.ToString();
            var controller = new EmbeddedController(new ControllerRegisters(host, location));
            if (!controller.IsThere())
            {
                host.Print("the embedded controller " + name + " does not answer");
                return null;
            }

            host.Print("using the embedded controller " + name);
            number = location.Event;
            host.Controller = controller;
            interpreter.Controller = location.Node ?? interpreter.Names.Root;
            return location.Node == null ? null : new ControllerEvents(interpreter, host, controller, location.Node);
        }
    }
}
