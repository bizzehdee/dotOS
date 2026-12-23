#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Devices;
using DotKernel.AcpiSubsystem.EmbeddedControl;
using DotKernel.Hardware;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.AcpiSubsystem
{
    /// <summary><see cref="IAcpi"/> (#62): takes the tables, then loads and initialises them on a thread with the interpreter's stack, which afterwards reports the devices (#65) and runs the events' methods.</summary>
    internal sealed class AcpiService : IAcpi
    {
        // How often the controller is asked for events, until its interrupt is handled (#66).
        private const ulong EventNanoseconds = 500_000_000;
        private const ulong DevicesBit = 1;

        private static Lock s_lock;

        private readonly FirmwareRegions _regions;
        private readonly Notification _wake;
        private Endpoint _deviceManager;
        private bool _given;
        private bool _ready;
        private uint _devices;
        private uint _problems;

        public AcpiService(FirmwareRegions regions, Notification wake)
        {
            _regions = regions;
            _wake = wake;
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

        // The DSDT, which decides the integers' size, then the SSDTs, then the PSDTs of old firmware (ACPI 6.x, "Definition Blocks").
        private void Load(FirmwareTables tables)
        {
            var host = new AcpiHost(tables, _regions);
            var interpreter = new AmlInterpreter(host);
            var start = Clock.MonotonicNanoseconds;
            foreach (var signature in new[] { "DSDT", "SSDT", "PSDT" })
            {
                for (var i = 0; i < tables.Count; i++)
                {
                    var table = tables.Get(i);
                    if (table == null || !tables.Is(i, signature) || (signature != "DSDT" && interpreter.TableCount == 0))
                        continue;
                    var loaded = interpreter.Load(table);
                    if (loaded.Error != AmlError.None)
                        host.LoadProblem(loaded.Error, loaded.Where.Length == 0 ? signature : loaded.Where);
                    if (signature == "DSDT")
                        break;
                }
            }

            var events = StartController(tables, host, interpreter);
            var devices = interpreter.Initialize();
            const ulong nanosecondsPerMillisecond = 1_000_000;
            Debug.Print("loaded " + interpreter.TableCount.ToString() + " tables, " + devices.ToString() + " devices, "
                + host.Problems.ToString() + " problems in " + ((Clock.MonotonicNanoseconds - start) / nanosecondsPerMillisecond).ToString() + " ms");
            s_lock.Enter();
            _devices = (uint)devices;
            _problems = (uint)host.Problems;
            _ready = true;
            s_lock.Exit();
            var found = FindDevices(tables, host, interpreter);
            while (true)
            {
                // Signalled for each Device that Init names, also one named before the devices were found.
                var status = events == null ? _wake.Wait(out _) : _wake.Wait(EventNanoseconds, out _);
                if (status == Status.Ok)
                    Report(found, host);
                else if (status != Status.TimedOut)
                    return;
                events?.Handle();
            }
        }

        private static System.Collections.Generic.List<FoundDevice> FindDevices(FirmwareTables tables, AcpiHost host, AmlInterpreter interpreter) =>
            new DeviceFinder(interpreter, tables.Find("APIC", string.Empty, string.Empty), tables.EcamWindows, Platform.Architecture == "x64", host.Print).Find();

        private void Report(System.Collections.Generic.List<FoundDevice> found, AcpiHost host)
        {
            s_lock.Enter();
            var devices = _deviceManager;
            _deviceManager = default;
            s_lock.Exit();
            if (!devices.IsValid)
                return;
            new DeviceReporter(new DeviceManagerProxy(devices), host.Print).Report(found);
            devices.Close();
        }

        // Before the devices' own methods run, since they may use the controller. Null when it can give no events.
        private static ControllerEvents? StartController(FirmwareTables tables, AcpiHost host, AmlInterpreter interpreter)
        {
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
            host.Controller = controller;
            interpreter.Controller = location.Node ?? interpreter.Names.Root;
            return location.Node == null ? null : new ControllerEvents(interpreter, host, controller, location.Node);
        }
    }
}
