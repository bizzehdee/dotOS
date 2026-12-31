using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Block.VirtioBlk
{
    /// <summary>
    /// Virtio disks (#70), each published as an <see cref="IBlockDevice"/>. A transitional device, which QEMU makes of a disk on
    /// the root bus, is driven through its modern interface too.
    /// </summary>
    [Driver("virtio-blk", Version = "0.1.0")]
    [MatchPci(0x1AF4, 0x1042)]
    [MatchPci(0x1AF4, 0x1001)]
    [Provides(typeof(IBlockDevice))]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.Dma)]
    internal sealed class VirtioBlkDriver : IDriver, IResumableDriver
    {
        private readonly List<Attached> _disks = new List<Attached>();

        private static int Main() => DriverHost.Run(new VirtioBlkDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = VirtioPciDevice.Open(device, out var transport);
            if (status != Status.Ok)
            {
                Debug.Print("device " + device.Id + " has no modern virtio interface: " + ((ulong)status).ToString());
                return status;
            }

            var irq = Interrupt(device, transport);
            status = VirtioDisk.Open(transport, bytes => device.AllocateDma(bytes, out var buffer) == Status.Ok ? buffer : null,
                irq == null ? VirtioPciDevice.NoVector : (ushort)0, new CompletionWait(irq == null ? null : irq.Wait), out var disk);
            DiskServer server = null;
            if (status == Status.Ok)
                status = DiskServer.Start(device, disk, out server);
            if (status != Status.Ok)
            {
                Debug.Print("device " + device.Id + " is no disk this drives: " + ((ulong)status).ToString());
                transport.Reset();
                irq?.Close();
                return status;
            }

            _disks.Add(new Attached(device.Id, transport, disk, server, irq));
            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            for (var i = _disks.Count - 1; i >= 0; i--)
            {
                if (_disks[i].Device != device.Id)
                    continue;
                _disks[i].Stop(surprise);
                _disks.RemoveAt(i);
            }

            return Status.Ok;
        }

        public Status Stop()
        {
            foreach (var disk in _disks)
                disk.Stop(false);
            _disks.Clear();
            return Status.Ok;
        }

        public Status Suspend()
        {
            foreach (var disk in _disks)
                disk.Suspend();
            return Status.Ok;
        }

        // A disk that does not come back refuses what is asked of it; the others go on.
        public Status Resume()
        {
            foreach (var disk in _disks)
                disk.Resume();
            return Status.Ok;
        }

        // Null where there are no MSIs, or the device cannot send them: the disk is then polled.
        private static Irq Interrupt(DeviceContext device, VirtioPciDevice transport)
        {
            if (device.MessageInterrupt(out var irq) != Status.Ok)
                return null;
            if (transport.UseMsiX(irq.MsiAddress, irq.MsiData) == Status.Ok)
                return irq;
            irq.Close();
            return null;
        }

        private sealed class Attached
        {
            private readonly VirtioPciDevice _transport;
            private readonly VirtioDisk _disk;
            private readonly DiskServer _server;
            private readonly Irq _irq;

            public Attached(ulong device, VirtioPciDevice transport, VirtioDisk disk, DiskServer server, Irq irq)
            {
                _disk = disk;
                _irq = irq;
                Device = device;
                _transport = transport;
                _server = server;
            }

            public ulong Device { get; }

            public void Suspend() => _server.Suspend();

            public void Resume()
            {
                var status = _disk.Restart();
                if (status != Status.Ok)
                    Debug.Print("device " + Device + ": the disk did not come back: " + ((ulong)status).ToString());
                _server.Resume();
            }

            // The device must have let go of its queue before the memory is freed.
            public void Stop(bool surprise)
            {
                _server.Stop();
                if (!surprise)
                    _transport.Reset();
                _irq?.Close();
            }
        }
    }
}
