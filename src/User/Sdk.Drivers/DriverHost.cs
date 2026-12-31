using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers
{
    /// <summary>
    /// Runs a driver instance for Device (#51): serves <see cref="IDriverControl"/> on the control endpoint Device gave it
    /// (its first grant), turning Device's calls into the <see cref="IDriver"/>'s, with each device's resources gathered
    /// into its <see cref="DeviceContext"/>; its second grant is its badged capability to Device. A driver's Main is
    /// <c>return DriverHost.Run(new MyDriver());</c>.
    /// </summary>
    public static class DriverHost
    {
        public static int Run(IDriver driver)
        {
            var control = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var manager = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            if (!control.IsValid || !manager.IsValid)
            {
                Debug.Print("driver: started without Device's capabilities");
                return 1;
            }

            var status = IpcServer.Serve(control, new DriverControlDispatcher(new Control(driver, new DeviceManagerProxy(manager))));

            // The driver's own threads (each device's server) would keep the process alive: Device ends it as a whole.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }

        private sealed class Control : IDriverControl
        {
            private const int MaxDevices = 32;

            private readonly IDriver _driver;
            private readonly DeviceManagerProxy _manager;
            private readonly DeviceContext[] _devices = new DeviceContext[MaxDevices];

            public Control(IDriver driver, DeviceManagerProxy manager)
            {
                _driver = driver;
                _manager = manager;
            }

            public Status Start() => _driver.Start();

            public Status GiveResource(ulong device, Capability resource, ResourceKind kind, byte index, ulong a, ulong b)
            {
                var context = Find(device) ?? Make(device);
                if (context != null && context.Add(resource.Handle, kind, index, a, b))
                    return Status.Ok;
                resource.Close();
                return Status.QuotaExceeded;
            }

            public Status AddDevice(ulong device, string matchKey)
            {
                var context = Find(device) ?? Make(device);
                if (context == null)
                    return Status.QuotaExceeded;
                context.MatchKey = matchKey;
                var status = _driver.AddDevice(context);
                // Device takes back what a refused one was given, and gives it anew if it asks again.
                if (status != Status.Ok)
                    Forget(context);
                return status;
            }

            // #57: the device's endpoints are shut and its interrupt waits woken with DeviceRemoved, then the driver quiesces
            // it (or, by surprise, fails what is outstanding without touching it).
            public Status RemoveDevice(ulong device, bool surprise)
            {
                var context = Find(device);
                if (context == null)
                    return Status.InvalidArgument;
                context.BeginRemoval();
                var status = _driver.RemoveDevice(context, surprise);
                Forget(context);
                return status;
            }

            private void Forget(DeviceContext context)
            {
                context.CloseAll();
                for (var i = 0; i < MaxDevices; i++)
                {
                    if (_devices[i] == context)
                        _devices[i] = null;
                }
            }

            public Status Stop() => _driver.Stop();

            public Status Suspend()
            {
                var status = _driver.Suspend();
                for (var i = 0; i < MaxDevices && (status is Status.Ok or Status.NotImplemented); i++)
                    _devices[i]?.SaveConfiguration();
                return status;
            }

            public Status Resume()
            {
                // Also for a driver that is started anew: the next one needs its devices to answer. One that is gone is the driver's to find out: its
                // registers read all ones.
                for (var i = 0; i < MaxDevices; i++)
                    _devices[i]?.RestoreConfiguration();
                return _driver is IResumableDriver resumable ? resumable.Resume() : Status.NotImplemented;
            }

            public Status Notify(ulong device, uint value) =>
                !(_driver is INotifiedDriver notified) ? Status.NotImplemented : Find(device) is { } context ? notified.Notify(context, value) : Status.InvalidArgument;

            public Status CheckSlot(ulong device, uint bus, uint slot) =>
                !(_driver is ISlotDriver slots) ? Status.NotImplemented : Find(device) is { } context ? slots.CheckSlot(context, bus, slot) : Status.InvalidArgument;

            public Status EjectSlot(ulong device, uint bus, uint slot) =>
                !(_driver is ISlotDriver slots) ? Status.NotImplemented : Find(device) is { } context ? slots.EjectSlot(context, bus, slot) : Status.InvalidArgument;

            public Status EjectEnded(ulong device, uint bus, uint slot, bool isEmpty) =>
                !(_driver is ISlotDriver slots) ? Status.NotImplemented : Find(device) is { } context ? slots.EjectEnded(context, bus, slot, isEmpty) : Status.InvalidArgument;

            public Status HasDevice(ulong device, out bool isThere)
            {
                var context = Find(device);
                isThere = context != null && context.HasDevice();
                return context != null ? Status.Ok : Status.InvalidArgument;
            }

            private DeviceContext Find(ulong device)
            {
                for (var i = 0; i < MaxDevices; i++)
                {
                    if (_devices[i] != null && _devices[i].Id == device)
                        return _devices[i];
                }

                return null;
            }

            private DeviceContext Make(ulong device)
            {
                for (var i = 0; i < MaxDevices; i++)
                {
                    if (_devices[i] == null)
                        return _devices[i] = new DeviceContext(device, _manager);
                }

                return null;
            }
        }
    }
}
