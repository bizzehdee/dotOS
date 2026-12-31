#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Fs
{
    /// <summary>Opens the filesystem on a volume; null, with the reason, when it cannot be used.</summary>
    internal delegate IServedVolume? VolumeOpener(VolumeBytes volume, out Status status);

    /// <summary>
    /// A driver of one filesystem's volumes (#76): each is opened and served on a thread of its own, and its changes are handed on when they
    /// are a second old. The removal comes on another thread than the requests, and waits for the one that is running.
    /// </summary>
    internal sealed class VolumeDriver : IDriver, IResumableDriver
    {
        private readonly System.Collections.Generic.Dictionary<ulong, VolumeServer> _volumes = new System.Collections.Generic.Dictionary<ulong, VolumeServer>();
        private readonly VolumeOpener _open;

        public VolumeDriver(VolumeOpener open) => _open = open;

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Volume(out var volume);
            if (status != Status.Ok)
                return status;
            var server = new VolumeServer(device, volume, _open);
            _volumes[device.Id] = server;
            return Thread.Start(server.Run) == null ? Status.QuotaExceeded : Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) =>
            _volumes.Remove(device.Id, out var server) ? server.Stop(surprise) : Status.InvalidArgument;

        public Status Stop() => Status.Ok;

        // The disk's driver keeps what is asked of it until the machine is awake.
        public Status Suspend() => Status.Ok;

        public Status Resume() => Status.Ok;
    }

    internal sealed class VolumeServer : IIpcDispatcher
    {
        private const ulong ChangedBit = 1;
        private const ulong StoppedBit = 2;
        private const ulong WriteBackNanoseconds = 1_000_000_000;

        private readonly DeviceContext _device;
        private readonly BlockDeviceProxy _session;
        private readonly VolumeOpener _open;
        private Lock _lock = new Lock();                    // around everything below
        private FileSystemDriverDispatcher? _dispatcher;
        private IServedVolume? _volume;
        private Endpoint _endpoint;
        private Notification _work;
        private bool _isStopped;
        private bool _isWaiting;                            // the other thread knows of the changes there are

        public VolumeServer(DeviceContext device, BlockDeviceProxy volume, VolumeOpener open)
        {
            _device = device;
            _session = volume;
            _open = open;
        }

        public ushort Protocol => IFileSystemDriver.Protocol;

        public void Run()
        {
            var bytes = VolumeBytes.Open(_session, out var status);
            var volume = bytes == null ? null : _open(bytes, out status);
            var endpoint = volume == null ? default : Endpoint.Create(out status);
            var work = status == Status.Ok ? Notification.Create(out status) : default;
            _lock.Enter();
            if (status == Status.Ok && _isStopped)
                status = Status.DeviceRemoved;
            if (status == Status.Ok)
            {
                _volume = volume;
                _dispatcher = new FileSystemDriverDispatcher(volume!);
                _endpoint = endpoint;
                _work = work;
                status = Thread.Start(WriteBack) == null ? Status.QuotaExceeded : _device.Publish(endpoint);
            }

            _lock.Exit();
            if (status != Status.Ok)
            {
                Debug.Print("volume " + _device.Id + " cannot be used: " + ((ulong)status).ToString());
                return;
            }

            IpcServer.Serve(endpoint, this);
        }

        public Status Dispatch(ushort method, ref IpcReader request, ref IpcWriter reply)
        {
            _lock.Enter();
            var status = _isStopped ? Status.DeviceRemoved : _dispatcher!.Dispatch(method, ref request, ref reply);
            if (!_isStopped && !_isWaiting && _volume!.HasChanges)
            {
                _isWaiting = true;
                _work.Signal(ChangedBit);
            }

            _lock.Exit();
            return status;
        }

        public Status Stop(bool isGone)
        {
            _lock.Enter();
            _isStopped = true;
            var isLost = isGone && _volume != null && _volume.HasChanges;
            var status = isGone || _volume == null ? Status.Ok : _volume.Finish();
            if (_endpoint.IsValid)
                _endpoint.Close();
            if (_work.IsValid)
                _work.Signal(StoppedBit);
            _lock.Exit();
            if (isLost)
                Debug.Print("volume " + _device.Id + " went before its last changes were written: they are lost");
            if (status != Status.Ok)
                Debug.Print("volume " + _device.Id + " could not be written out: " + ((ulong)status).ToString());
            return status;
        }

        // Sleeps while there is nothing to hand on.
        private void WriteBack()
        {
            while (_work.Wait(out var bits) == Status.Ok && (bits & StoppedBit) == 0)
            {
                Thread.Sleep(WriteBackNanoseconds / 1_000_000);
                _lock.Enter();
                _isWaiting = false;
                var status = _isStopped ? Status.Ok : _volume!.WriteBack();
                _lock.Exit();
                if (status != Status.Ok)
                    Debug.Print("volume " + _device.Id + " could not take changes: " + ((ulong)status).ToString());
            }
        }
    }
}
