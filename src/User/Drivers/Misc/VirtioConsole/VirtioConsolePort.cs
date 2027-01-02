#nullable enable
using System;
using System.Threading;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Drivers.VirtioConsole
{
    /// <summary>
    /// The bytes of one port of a virtio console (#61; VIRTIO 1.2 §5.3), by its two queues. Bytes the
    /// client has not read yet stay in the receive buffers, which go back to the device only once read, so a host that
    /// floods the port waits instead of filling memory. Not thread-safe: the driver holds one lock around it.
    /// </summary>
    internal sealed class VirtioConsolePort
    {
        private const int QueueSize = 8;
        private const int BufferBytes = 512;
        private const int TransmitPolls = 3000;         // of a millisecond each

        private readonly VirtioPciDevice _device;
        private readonly int _receiveQueue;
        private readonly Virtqueue _receive;
        private readonly Virtqueue _transmit;
        private readonly DmaBuffer _incoming;
        private readonly DmaBuffer _outgoing;

        // Filled receive buffers in the order they came, as rings: which buffer, and how many bytes; how much of the oldest
        // has been read.
        private readonly int[] _filled = new int[QueueSize];
        private readonly int[] _lengths = new int[QueueSize];
        private int _filledFirst;
        private int _filledCount;
        private int _read;

        // Which buffer each receive request holds.
        private readonly int[] _bufferOf = new int[QueueSize];

        // The one segment of the request being added.
        private readonly VirtqueueSegment[] _segment = new VirtqueueSegment[1];

        private VirtioConsolePort(VirtioPciDevice device, int receiveQueue, Virtqueue receive, Virtqueue transmit, DmaBuffer incoming, DmaBuffer outgoing)
        {
            _device = device;
            _receiveQueue = receiveQueue;
            _receive = receive;
            _transmit = transmit;
            _incoming = incoming;
            _outgoing = outgoing;
        }

        /// <summary>The device broke its queues' rules, or went away: nothing more will come.</summary>
        public bool IsBroken => _receive.IsBroken || _transmit.IsBroken;

        /// <summary>Whether bytes wait to be read.</summary>
        public bool HasData => _filledCount != 0;

        /// <summary>
        /// Brings the device up with DMA memory from <paramref name="allocate"/> (null when it has none), for the port that
        /// <paramref name="control"/> found, or the only one. Received bytes interrupt through <paramref name="vector"/>; transmission is polled.
        /// </summary>
        public static Status Open(VirtioPciDevice device, Func<int, DmaBuffer?> allocate, ushort vector, PortControl? control, out VirtioConsolePort? port)
        {
            port = null;
            var receiveMemory = allocate(Virtqueue.BytesFor(QueueSize));
            var transmitMemory = allocate(Virtqueue.BytesFor(QueueSize));
            var incoming = allocate(QueueSize * BufferBytes);
            var outgoing = allocate(BufferBytes);
            if (receiveMemory == null || transmitMemory == null || incoming == null || outgoing == null)
                return Status.QuotaExceeded;
            var status = Virtqueue.Create(receiveMemory, QueueSize, out var receive);
            if (status == Status.Ok)
                status = Virtqueue.Create(transmitMemory, QueueSize, out var transmit) == Status.Ok && transmit != null && receive != null
                    ? Enable(device, receive, transmit, vector, control, new VirtioConsolePort(device, control == null ? 0 : control.ReceiveQueue, receive, transmit, incoming, outgoing), out port)
                    : Status.InvalidArgument;
            return status;
        }

        private static Status Enable(VirtioPciDevice device, Virtqueue receive, Virtqueue transmit, ushort vector, PortControl? control, VirtioConsolePort opened,
            out VirtioConsolePort? port)
        {
            port = null;
            var status = device.EnableQueue(opened._receiveQueue, receive, vector);
            if (status == Status.Ok)
                status = device.EnableQueue(opened._receiveQueue + 1, transmit, VirtioPciDevice.NoVector);
            if (status == Status.Ok && control != null)
                status = control.EnableQueues();
            if (status != Status.Ok)
                return status;
            for (var buffer = 0; buffer < QueueSize; buffer++)
                opened.Offer(buffer);
            device.Start();
            opened.PublishReceive();
            status = control == null ? Status.Ok : control.OpenPort();
            if (status == Status.Ok)
                port = opened;
            return status;
        }

        /// <summary>Takes in what the device has received; true when new bytes wait.</summary>
        public bool Service()
        {
            var any = false;
            while (_receive.TryTake(out var request, out var written))
            {
                var buffer = _bufferOf[request];
                if (written == 0)
                {
                    Offer(buffer);
                    PublishReceive();
                    continue;
                }

                // The queue has checked `written` against the buffer's length.
                _incoming.SyncForCpu(buffer * BufferBytes, (int)written);
                var at = (_filledFirst + _filledCount) % QueueSize;
                _filled[at] = buffer;
                _lengths[at] = (int)written;
                _filledCount++;
                any = true;
            }

            return any;
        }

        /// <summary>Moves at most <paramref name="destination"/>'s length of what waits into it, and says how much.</summary>
        public int Read(Span<byte> destination)
        {
            var done = 0;
            while (done < destination.Length && _filledCount != 0)
            {
                var buffer = _filled[_filledFirst];
                var length = _lengths[_filledFirst];
                var take = Smaller(length - _read, destination.Length - done);
                _incoming.Span.Slice(buffer * BufferBytes + _read, take).CopyTo(destination.Slice(done));
                done += take;
                _read += take;
                if (_read < length)
                    break;
                _read = 0;
                _filledFirst = (_filledFirst + 1) % QueueSize;
                _filledCount--;
                Offer(buffer);
                PublishReceive();
            }

            return done;
        }

        /// <summary>Sends <paramref name="data"/>, waiting for the device to take each piece; TimedOut when it does not.</summary>
        public Status Write(ReadOnlySpan<byte> data)
        {
            while (data.Length != 0)
            {
                var length = Smaller(data.Length, BufferBytes);
                // The buffer may still be the device's after a write that timed out.
                var status = Drain();
                if (status != Status.Ok)
                    return status;
                data.Slice(0, length).CopyTo(_outgoing.Span);
                _outgoing.SyncForDevice(0, length);
                _segment[0] = new VirtqueueSegment(_outgoing.PhysicalAddress, (uint)length, false);
                status = _transmit.Add(_segment, out _);
                if (status != Status.Ok)
                    return status;
                if (_transmit.Publish())
                    _device.Notify(_receiveQueue + 1);
                data = data.Slice(length);
            }

            return Drain();
        }

        // Until the device has given every transmit request back.
        private Status Drain()
        {
            for (var i = 0; i < TransmitPolls; i++)
            {
                while (_transmit.TryTake(out _, out _))
                {
                }

                if (_transmit.IsBroken)
                    return Status.PeerDied;
                if (_transmit.Free == _transmit.Size)
                    return Status.Ok;
                if (_device.IsUnusable)
                    return Status.DeviceRemoved;
                Thread.Sleep(1);
            }

            return Status.TimedOut;
        }

        // Gives receive buffer `buffer` to the device, at the next PublishReceive.
        private void Offer(int buffer)
        {
            _segment[0] = new VirtqueueSegment(_incoming.PhysicalAddress + (ulong)(buffer * BufferBytes), BufferBytes, true);
            _incoming.SyncForDevice(buffer * BufferBytes, BufferBytes);
            if (_receive.Add(_segment, out var request) == Status.Ok)
                _bufferOf[request] = buffer;
        }

        private static int Smaller(int a, int b) => a < b ? a : b;

        private void PublishReceive()
        {
            if (_receive.Publish())
                _device.Notify(_receiveQueue);
        }
    }
}
