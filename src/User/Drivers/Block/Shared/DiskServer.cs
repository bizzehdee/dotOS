using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Block
{
    /// <summary>Publishes one disk (#70) and serves it on a thread of its own, one request after the other.</summary>
    internal sealed class DiskServer
    {
        private readonly BlockRequests _requests;
        private readonly Endpoint _endpoint;
        private bool _stopped;

        private DiskServer(BlockRequests requests, Endpoint endpoint)
        {
            _requests = requests;
            _endpoint = endpoint;
        }

        public static Status Start(DeviceContext device, IDisk disk, out DiskServer server)
        {
            server = null;
            var endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return status;
            var started = new DiskServer(new BlockRequests(disk), endpoint);
            if (Thread.Start(() => IpcServer.Serve(endpoint, new BlockDeviceDispatcher(started._requests))) == null)
                status = Status.QuotaExceeded;
            if (status == Status.Ok)
                status = device.Publish(endpoint);
            if (status != Status.Ok)
            {
                endpoint.Close();
                return status;
            }

            Debug.Print("device " + device.Id + ": " + disk.Blocks + " blocks of " + disk.BlockBytes + " bytes, " + disk.MaxBlocks + " at once"
                + (disk.IsReadOnly ? ", read-only" : string.Empty));
            server = started;
            return Status.Ok;
        }

        /// <summary>Once this returns, no request touches the device until <see cref="Resume"/> (#109).</summary>
        public void Suspend() => _requests.Suspend();

        public void Resume() => _requests.Resume();

        /// <summary>Once this returns, no request touches the device.</summary>
        public void Stop()
        {
            if (_stopped)
                return;
            _stopped = true;
            _requests.Stop();
            _endpoint.Close();
        }
    }
}
