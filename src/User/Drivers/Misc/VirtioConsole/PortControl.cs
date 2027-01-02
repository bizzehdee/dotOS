#nullable enable
using System;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Drivers.VirtioConsole
{
    /// <summary>
    /// A virtio console's control queues (#196; VIRTIO 1.2 §5.3.6.2): which port the device has, and the name that whoever set the machine up
    /// gave it. A device's queues are fixed once it runs and a port is known only then, so <see cref="Find"/> lets it run, listens, and
    /// resets it; it then runs for good with the queues of that port alone. One port for each device: the first it reports.
    /// </summary>
    internal sealed class PortControl
    {
        private const ulong FeatureMultiport = 1UL << 1;
        private const ulong MaxPortsAt = 4;                     // in the device's configuration
        private const int ReceiveControl = 2;
        private const int TransmitControl = 3;
        private const int QueueSize = 8;
        private const int BufferBytes = 128;
        private const int MessageBytes = 8;                     // id, event, value; a name follows
        private const int MaxName = 64;
        private const int Polls = 1000;                         // of a millisecond each
        private const int PollsForName = 50;                    // once the port is there

        private const int DeviceReady = 0;
        private const int DeviceAdd = 1;
        private const int PortReady = 3;
        private const int PortOpen = 6;
        private const int PortName = 7;

        private readonly VirtioPciDevice _device;
        private readonly DmaBuffer _receiveMemory;
        private readonly DmaBuffer _transmitMemory;
        private readonly DmaBuffer _incoming;
        private readonly DmaBuffer _outgoing;
        private readonly VirtqueueSegment[] _segment = new VirtqueueSegment[1];
        private readonly int[] _bufferOf = new int[QueueSize];
        private Virtqueue? _receive;
        private Virtqueue? _transmit;
        private uint _maxPorts;
        private int _port = -1;

        private PortControl(VirtioPciDevice device, DmaBuffer receiveMemory, DmaBuffer transmitMemory, DmaBuffer incoming, DmaBuffer outgoing)
        {
            _device = device;
            _receiveMemory = receiveMemory;
            _transmitMemory = transmitMemory;
            _incoming = incoming;
            _outgoing = outgoing;
        }

        /// <summary>Empty when it has none.</summary>
        public string Name { get; private set; } = string.Empty;

        /// <summary>The port's first queue; the one it transmits on follows.</summary>
        public int ReceiveQueue => _port == 0 ? 0 : 2 * _port + 2;

        /// <summary>
        /// Leaves the device reset and its features agreed on. <paramref name="control"/> is null for a device of one port without control queues.
        /// <see cref="Status.NotFound"/> when it reports no port.
        /// </summary>
        public static Status Find(VirtioPciDevice device, Func<int, DmaBuffer?> allocate, out PortControl? control)
        {
            control = null;
            var status = device.Negotiate(FeatureMultiport, out var accepted);
            if (status != Status.Ok || (accepted & FeatureMultiport) == 0)
                return status;
            var receiveMemory = allocate(Virtqueue.BytesFor(QueueSize));
            var transmitMemory = allocate(Virtqueue.BytesFor(QueueSize));
            var incoming = allocate(QueueSize * BufferBytes);
            var outgoing = allocate(MessageBytes);
            if (receiveMemory == null || transmitMemory == null || incoming == null || outgoing == null)
                return Status.QuotaExceeded;
            var found = new PortControl(device, receiveMemory, transmitMemory, incoming, outgoing);
            if (!device.TryReadConfig32(MaxPortsAt, out found._maxPorts))
                return Status.DeviceError;
            status = found.EnableQueues();
            if (status == Status.Ok)
            {
                device.Start();
                status = found.Listen();
            }

            if (status == Status.Ok)
                status = device.Negotiate(FeatureMultiport, out _);
            if (status == Status.Ok)
                control = found;
            return status;
        }

        /// <summary>Between the agreement on features and the start.</summary>
        public Status EnableQueues()
        {
            var status = Virtqueue.Create(_receiveMemory, QueueSize, out _receive);
            if (status == Status.Ok)
                status = Virtqueue.Create(_transmitMemory, QueueSize, out _transmit);
            if (status == Status.Ok)
                status = _device.EnableQueue(ReceiveControl, _receive!, VirtioPciDevice.NoVector);
            if (status == Status.Ok)
                status = _device.EnableQueue(TransmitControl, _transmit!, VirtioPciDevice.NoVector);
            for (var i = 0; status == Status.Ok && i < QueueSize; i++)
                status = Offer(i);
            return status;
        }

        /// <summary>
        /// Once the device runs for good: bytes may come and go. What it says afterwards is not read; it drops that when it has no buffers left.
        /// </summary>
        public Status OpenPort()
        {
            PublishReceive();
            var status = Send(0, DeviceReady);
            if (status == Status.Ok)
                status = Send(_port, PortReady);
            return status == Status.Ok ? Send(_port, PortOpen) : status;
        }

        private Status Listen()
        {
            PublishReceive();
            var status = Send(0, DeviceReady);
            var left = Polls;
            while (status == Status.Ok && left-- > 0 && Name.Length == 0)
            {
                while (status == Status.Ok && _receive!.TryTake(out var request, out var written))
                {
                    var buffer = _bufferOf[request];
                    _incoming.SyncForCpu(buffer * BufferBytes, BufferBytes);
                    var had = _port;
                    Take(_incoming.Span.Slice(buffer * BufferBytes, (int)written));
                    status = Offer(buffer);
                    PublishReceive();
                    if (had >= 0 || _port < 0)
                        continue;
                    status = Send(_port, PortReady);            // the name comes in answer to this
                    left = PollsForName;
                }

                if (_receive!.IsBroken)
                    return Status.DeviceError;
                if (Name.Length == 0)
                    Thread.Sleep(1);
            }

            return status != Status.Ok ? status : _port < 0 ? Status.NotFound : Status.Ok;
        }

        private void Take(ReadOnlySpan<byte> message)
        {
            if (message.Length < MessageBytes)
                return;
            var id = (uint)(message[0] | message[1] << 8 | message[2] << 16 | message[3] << 24);
            var what = message[4] | message[5] << 8;
            if (what == DeviceAdd && _port < 0 && id < _maxPorts && 2 * (ulong)id + 3 < (ulong)_device.Queues)
                _port = (int)id;
            else if (what == PortName && _port >= 0 && id == (uint)_port)
                Name = Text(message.Slice(MessageBytes));
        }

        // Plain characters only, as it goes into comparisons and the log. QEMU ends it with a zero byte, which the specification says is not there.
        private static string Text(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length != 0 && bytes[bytes.Length - 1] == 0)
                bytes = bytes.Slice(0, bytes.Length - 1);
            if (bytes.Length > MaxName)
                return string.Empty;
            var chars = new char[bytes.Length];
            for (var i = 0; i < chars.Length; i++)
            {
                if (bytes[i] <= ' ' || bytes[i] > '~')
                    return string.Empty;
                chars[i] = (char)bytes[i];
            }

            return new string(chars);
        }

        // Every message of the driver's has the value 1: ready, or open.
        private Status Send(int port, int what)
        {
            var message = _outgoing.Span;
            message[0] = (byte)port;
            message[1] = (byte)(port >> 8);
            message[2] = message[3] = 0;
            message[4] = (byte)what;
            message[5] = 0;
            message[6] = 1;
            message[7] = 0;
            _outgoing.SyncForDevice(0, MessageBytes);
            _segment[0] = new VirtqueueSegment(_outgoing.PhysicalAddress, MessageBytes, false);
            var status = _transmit!.Add(_segment, out _);
            if (status != Status.Ok)
                return status;
            if (_transmit.Publish())
                _device.Notify(TransmitControl);
            for (var i = 0; i < Polls; i++)
            {
                if (_transmit.TryTake(out _, out _))
                    return Status.Ok;
                if (_transmit.IsBroken || _device.IsUnusable)
                    return Status.DeviceError;
                Thread.Sleep(1);
            }

            return Status.TimedOut;
        }

        private Status Offer(int buffer)
        {
            _segment[0] = new VirtqueueSegment(_incoming.PhysicalAddress + (ulong)(buffer * BufferBytes), BufferBytes, true);
            _incoming.SyncForDevice(buffer * BufferBytes, BufferBytes);
            var status = _receive!.Add(_segment, out var request);
            if (status == Status.Ok)
                _bufferOf[request] = buffer;
            return status;
        }

        private void PublishReceive()
        {
            if (_receive!.Publish())
                _device.Notify(ReceiveControl);
        }
    }
}
