using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Block
{
    /// <summary>
    /// What the drivers of controllers with several disks share (#70, plan §8.2): the controller is one device, and each disk found
    /// behind it is reported as its child with a match key of the driver's own, so that it comes back to this instance as a device
    /// with a name and sessions of its own.
    /// </summary>
    internal abstract class DiskControllerDriver : IDriver
    {
        private readonly List<Attached> _controllers = new List<Attached>();
        private Lock _lock;             // around the lists: disks are found on another thread

        /// <summary>The match key its disks are reported with, which its manifest names too.</summary>
        protected abstract string DiskKey { get; }

        /// <summary>Maps the controller and takes its memory and its interrupt, null when it is polled; it is not to wait for the hardware.</summary>
        protected abstract Status Open(DeviceContext device, out IDiskController controller, out Irq irq);

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            if (device.MatchKey == DiskKey)
                return AddDisk(device);
            var status = Open(device, out var controller, out var irq);
            if (status != Status.Ok)
            {
                Debug.Print("device " + device.Id + " is no controller this drives: " + ((ulong)status).ToString());
                irq?.Close();
                return status;
            }

            var attached = new Attached(device, controller, irq);
            attached.Finder = Thread.Start(() => Find(attached));
            if (attached.Finder == null)
            {
                controller.Cancel();
                controller.Stop(false);
                irq?.Close();
                return Status.QuotaExceeded;
            }

            _lock.Enter();
            _controllers.Add(attached);
            _lock.Exit();
            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            _lock.Enter();
            Attached controller = null;
            Disk disk = null;
            foreach (var attached in _controllers)
            {
                controller = attached.Device.Id == device.Id ? attached : controller;
                foreach (var candidate in attached.Disks)
                    disk = candidate.Id == device.Id ? candidate : disk;
            }

            if (controller != null)
                _controllers.Remove(controller);
            _lock.Exit();
            // A disk stays in the list: the controller still has it, and it is not to be reported twice.
            disk?.Server?.Stop();
            controller?.Stop(surprise);
            return Status.Ok;
        }

        public Status Stop()
        {
            _lock.Enter();
            var controllers = _controllers.ToArray();
            _controllers.Clear();
            _lock.Exit();
            foreach (var controller in controllers)
                controller.Stop(false);
            return Status.Ok;
        }

        public Status Suspend() => Status.Ok;

        private void Find(Attached attached)
        {
            var disks = new List<IDisk>();
            var status = attached.Controller.FindDisks(disks);
            if (status != Status.Ok)
                Debug.Print("device " + attached.Device.Id + ": the controller does not work: " + ((ulong)status).ToString());
            else
                Debug.Print("device " + attached.Device.Id + ": " + disks.Count + (disks.Count == 1 ? " disk" : " disks"));
            foreach (var disk in disks)
            {
                if (attached.Device.ReportChild(DiskKey, out var child) != Status.Ok)
                    return;             // the controller is being removed
                _lock.Enter();
                attached.Disks.Add(new Disk(child.Id, disk));
                _lock.Exit();
                child.Commit();
            }
        }

        private Status AddDisk(DeviceContext device)
        {
            _lock.Enter();
            Disk found = null;
            foreach (var attached in _controllers)
            {
                foreach (var disk in attached.Disks)
                    found = disk.Id == device.Id ? disk : found;
            }

            _lock.Exit();
            // Anyone who may report a child can use the key: only the disks this instance reported are known here.
            if (found == null)
                return Status.NotFound;
            var status = DiskServer.Start(device, found.Drive, out var server);
            found.Server = server;
            return status;
        }

        private sealed class Attached
        {
            private readonly Irq _irq;

            public Attached(DeviceContext device, IDiskController controller, Irq irq)
            {
                _irq = irq;
                Device = device;
                Controller = controller;
            }

            public DeviceContext Device { get; }

            public IDiskController Controller { get; }

            public List<Disk> Disks { get; } = new List<Disk>();

            public Thread Finder { get; set; }

            // Its disks may not have been taken back yet: they stop here too.
            public void Stop(bool surprise)
            {
                Controller.Cancel();
                Finder.Join();
                foreach (var disk in Disks)
                    disk.Server?.Stop();
                Controller.Stop(surprise);
                _irq?.Close();
            }
        }

        private sealed class Disk
        {
            public Disk(ulong id, IDisk drive)
            {
                Id = id;
                Drive = drive;
            }

            /// <summary>Device's number for it, from when it was reported.</summary>
            public ulong Id { get; }

            public IDisk Drive { get; }

            public DiskServer Server { get; set; }
        }
    }
}
