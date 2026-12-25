#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.TestFileSystem
{
    /// <summary>A filesystem driver over <see cref="StoredTree"/> (#75), with a thread for each volume.</summary>
    [Driver("test-fs", Version = "0.1.0", Kind = DriverKind.FileSystem)]
    [Provides(typeof(IFileSystemDriver))]
    [MatchVolumeType("75000000-0000-4000-8000-646b74657374")]
    [BootStart]
    internal sealed class Program : IDriver
    {
        private readonly Dictionary<ulong, Served> _volumes = new Dictionary<ulong, Served>();

        private static int Main() => DriverHost.Run(new Program());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Volume(out var volume);
            if (status != Status.Ok)
                return status;
            var served = new Served(device, volume);
            _volumes[device.Id] = served;
            return Thread.Start(served.Run) == null ? Status.QuotaExceeded : Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            if (!_volumes.Remove(device.Id, out var served))
                return Status.InvalidArgument;
            return served.Stop(surprise);
        }

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.NotImplemented;

        /// <summary>One volume. The removal comes on another thread than the requests, and waits for the one that is running.</summary>
        private sealed class Served : IIpcDispatcher
        {
            private readonly DeviceContext _device;
            private readonly BlockDeviceProxy _volume;
            private Lock _lock = new Lock();
            private FileSystemDriverDispatcher? _dispatcher;
            private StoredTree? _tree;
            private Endpoint _endpoint;
            private bool _isStopped;

            public Served(DeviceContext device, BlockDeviceProxy volume)
            {
                _device = device;
                _volume = volume;
            }

            public ushort Protocol => IFileSystemDriver.Protocol;

            public void Run()
            {
                var tree = StoredTree.Open(_volume, out var status);
                var endpoint = tree == null ? default : Endpoint.Create(out status);
                _lock.Enter();
                if (status == Status.Ok && _isStopped)
                    status = Status.DeviceRemoved;
                if (status == Status.Ok)
                {
                    _tree = tree;
                    _dispatcher = new FileSystemDriverDispatcher(tree!);
                    _endpoint = endpoint;
                    status = _device.Publish(endpoint);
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
                _lock.Exit();
                return status;
            }

            public Status Stop(bool isGone)
            {
                _lock.Enter();
                _isStopped = true;
                var status = isGone || _tree == null ? Status.Ok : _tree.Flush();
                if (_endpoint.IsValid)
                    _endpoint.Close();
                _lock.Exit();
                if (!isGone)
                    Debug.Print("volume " + _device.Id + " was written out: " + ((ulong)status).ToString());
                return status;
            }
        }
    }
}
