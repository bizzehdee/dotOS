#nullable enable
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Acpi
{
    /// <summary>
    /// What the drivers of <see cref="WatchedDevice"/>s share (#67): one thread refreshes every device when the firmware notifies and when its
    /// time has come, and each device is published, with a thread to serve it.
    /// </summary>
    internal abstract class WatchedDriver : IDriver, IResumableDriver, INotifiedDriver
    {
        private const ulong WakeBit = 1;

        private readonly List<Watched> _devices = new List<Watched>();
        private Lock _lock;
        private Notification _wake;

        /// <param name="firmware">Null when the firmware has nothing to say of the device.</param>
        /// <returns>Null when the driver cannot use it.</returns>
        protected abstract WatchedDevice? Create(DeviceContext device, IAcpiDevice? firmware);

        public Status Start()
        {
            _wake = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            return Thread.Start(Watch) == null ? Status.QuotaExceeded : Status.Ok;
        }

        public Status AddDevice(DeviceContext device)
        {
            IAcpiDevice? firmware = device.FirmwareObjects(out var proxy) == Status.Ok ? proxy : null;
            var made = Create(device, firmware);
            if (made == null)
                return Status.InvalidArgument;
            var watched = new Watched(made);
            // A device that cannot be published is still looked after: a thermal zone needs its fans.
            var status = Publish(device, watched);
            if (status != Status.Ok)
                Debug.Print("device " + device.Id.ToString() + " is not published: " + ((ulong)status).ToString());
            _lock.Enter();
            _devices.Add(watched);
            _lock.Exit();
            _wake.Signal(WakeBit);
            return Status.Ok;
        }

        public Status Notify(DeviceContext device, uint value)
        {
            _lock.Enter();
            var watched = Find(device.Id);
            if (watched != null)
                watched.DueAt = 0;
            _lock.Exit();
            if (watched == null)
                return Status.InvalidArgument;
            watched.Device.Notified(value);
            _wake.Signal(WakeBit);
            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            // The thread may be asking the firmware about it now; its handle goes next, which ends that.
            _lock.Enter();
            var watched = Find(device.Id);
            if (watched != null)
                _devices.Remove(watched);
            _lock.Exit();
            if (watched != null && watched.Endpoint.IsValid)
                watched.Endpoint.Close();
            return Status.Ok;
        }

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        /// <summary>Much can have happened while the machine slept: each device is looked at again now.</summary>
        public Status Resume()
        {
            _lock.Enter();
            foreach (var watched in _devices)
                watched.DueAt = 0;
            _lock.Exit();
            _wake.Signal(WakeBit);
            return Status.Ok;
        }

        private static Status Publish(DeviceContext device, Watched watched)
        {
            var endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return status;
            if (Thread.Start(() => IpcServer.Serve(endpoint, watched.Device.Dispatcher)) == null)
                status = Status.QuotaExceeded;
            else
                status = device.Publish(endpoint);
            if (status == Status.Ok)
                watched.Endpoint = endpoint;
            else
                endpoint.Close();
            return status;
        }

        private void Watch()
        {
            while (true)
            {
                var now = Clock.MonotonicNanoseconds;
                var next = WatchedDevice.Never;
                Watched? due = null;
                _lock.Enter();
                foreach (var watched in _devices)
                {
                    if (due == null && watched.DueAt <= now)
                        due = watched;
                    else if (watched.DueAt < next)
                        next = watched.DueAt;
                }

                // A notification that comes during the refresh sets it again.
                if (due != null)
                    due.DueAt = WatchedDevice.Never;
                _lock.Exit();
                if (due == null)
                {
                    var status = next == WatchedDevice.Never ? _wake.Wait(out _) : _wake.Wait(next - now, out _);
                    if (status != Status.Ok && status != Status.TimedOut)
                        return;
                    continue;
                }

                var period = due.Device.Refresh();
                now = Clock.MonotonicNanoseconds;
                _lock.Enter();
                if (due.DueAt == WatchedDevice.Never && period != WatchedDevice.Never)
                    due.DueAt = now + period;
                _lock.Exit();
            }
        }

        // Under the lock.
        private Watched? Find(ulong id)
        {
            foreach (var watched in _devices)
            {
                if (watched.Device.Id == id)
                    return watched;
            }

            return null;
        }

        private sealed class Watched
        {
            public Watched(WatchedDevice device) => Device = device;

            public WatchedDevice Device { get; }

            public Endpoint Endpoint { get; set; }

            /// <summary>On the monotonic clock; 0 for at once.</summary>
            public ulong DueAt { get; set; }
        }
    }
}
