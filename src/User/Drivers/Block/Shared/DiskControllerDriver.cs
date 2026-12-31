using System.Collections.Generic;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Block
{
    /// <summary>
    /// What the drivers of controllers with several disks share (#70, plan §8.2): the controller is one device, and each disk found
    /// behind it is reported as its child with a match key of the driver's own, so that it comes back to this instance as a device
    /// with a name and sessions of its own. Disks can come and go while it runs (#72).
    /// </summary>
    internal abstract class DiskControllerDriver : IDriver, ISlotDriver, IResumableDriver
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
            // A disk stays in the list: the controller still has it, and its slot may be about to lose its power.
            disk?.Stop();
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

        public Status Suspend()
        {
            foreach (var attached in Controllers())
                attached.Controller.Suspend();
            return Status.Ok;
        }

        public Status Resume()
        {
            foreach (var attached in Controllers())
                attached.Controller.Resume();
            return Status.Ok;
        }

        private Attached[] Controllers()
        {
            _lock.Enter();
            var controllers = _controllers.ToArray();
            _lock.Exit();
            return controllers;
        }

        /// <summary>Nothing to do: the controller says by itself what came and went.</summary>
        public Status CheckSlot(DeviceContext controller, uint bus, uint slot) => Status.Ok;

        public Status EjectSlot(DeviceContext controller, uint bus, uint slot)
        {
            var disk = InSlot(controller, slot, false, out _);
            return disk == null ? Status.Ok : controller.RemoveChild(disk.Id, surprise: false);
        }

        public Status EjectEnded(DeviceContext controller, uint bus, uint slot, bool isEmpty)
        {
            // Not one that was plugged in meanwhile: that one is in use.
            var disk = InSlot(controller, slot, true, out var attached);
            if (!isEmpty || disk == null)
                return Status.Ok;
            _lock.Enter();
            attached.Disks.Remove(disk);
            _lock.Exit();
            attached.Controller.PowerOff(disk.Drive);
            return Status.Ok;
        }

        private Disk InSlot(DeviceContext controller, uint slot, bool isStopped, out Attached owner)
        {
            Disk found = null;
            owner = null;
            _lock.Enter();
            foreach (var attached in _controllers)
            {
                if (attached.Device.Id != controller.Id)
                    continue;
                owner = attached;
                foreach (var disk in attached.Disks)
                    found = disk.IsStopped == isStopped && attached.Controller.SlotOf(disk.Drive) == (int)slot ? disk : found;
            }

            _lock.Exit();
            return found;
        }

        private void Find(Attached attached)
        {
            var gone = new List<IDisk>();
            var disks = new List<IDisk>();
            var status = attached.Controller.FindDisks(disks);
            if (status != Status.Ok)
                Debug.Print("device " + attached.Device.Id + ": the controller does not work: " + ((ulong)status).ToString());
            else
                Debug.Print("device " + attached.Device.Id + ": " + disks.Count + (disks.Count == 1 ? " disk" : " disks"));
            while (status == Status.Ok)
            {
                foreach (var disk in gone)
                    Remove(attached, disk);
                foreach (var disk in disks)
                {
                    if (!Report(attached, disk))
                        return;             // the controller is being removed
                }

                gone.Clear();
                disks.Clear();
                status = attached.Controller.WaitForChanges(gone, disks);
            }
        }

        private bool Report(Attached attached, IDisk disk)
        {
            if (attached.Device.ReportChild(DiskKey, out var child) != Status.Ok)
                return false;
            var slot = attached.Controller.SlotOf(disk);
            if (slot >= 0)
                child.Slot(0, (uint)slot, canEject: true);
            _lock.Enter();
            attached.Disks.Add(new Disk(child.Id, disk));
            _lock.Exit();
            child.Commit();
            return true;
        }

        // Once this returns nothing uses it, whether or not Device had handed it over yet.
        private void Remove(Attached attached, IDisk drive)
        {
            Disk gone = null;
            _lock.Enter();
            foreach (var disk in attached.Disks)
                gone = disk.Drive == drive ? disk : gone;
            if (gone != null)
                attached.Disks.Remove(gone);
            _lock.Exit();
            if (gone == null)
                return;                 // ejected
            gone.Stop();
            Debug.Print("device " + gone.Id + " is gone");
            attached.Device.RemoveChild(gone.Id, surprise: true);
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
            return found == null ? Status.NotFound : found.Start(device);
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
                    disk.Stop();
                Controller.Stop(surprise);
                _irq?.Close();
            }
        }

        private sealed class Disk
        {
            private Lock _lock;         // a disk can go while Device hands it over
            private DiskServer _server;

            public Disk(ulong id, IDisk drive)
            {
                Id = id;
                Drive = drive;
            }

            /// <summary>Device's number for it, from when it was reported.</summary>
            public ulong Id { get; }

            public IDisk Drive { get; }

            public bool IsStopped { get; private set; }

            public Status Start(DeviceContext device)
            {
                _lock.Enter();
                var status = IsStopped ? Status.DeviceRemoved : DiskServer.Start(device, Drive, out _server);
                _lock.Exit();
                return status;
            }

            /// <summary>For good: once this returns, no request touches the disk or its memory.</summary>
            public void Stop()
            {
                _lock.Enter();
                IsStopped = true;
                _server?.Stop();
                _lock.Exit();
            }
        }
    }
}
