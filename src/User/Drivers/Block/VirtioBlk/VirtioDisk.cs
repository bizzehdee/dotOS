#nullable enable
using System;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Block.VirtioBlk
{
    /// <summary>
    /// A virtio disk (#70; VIRTIO 1.2 §5.2) through its one request queue. A request that never ends, or a device that breaks the
    /// queue's rules, has the device reset and set up again: only then is the memory it was given its driver's again.
    /// </summary>
    internal sealed class VirtioDisk : IDisk
    {
        private const ulong FeatureSizeMax = 1UL << 1;
        private const ulong FeatureReadOnly = 1UL << 5;
        private const ulong FeatureBlockSize = 1UL << 6;
        private const ulong FeatureFlush = 1UL << 9;

        // The device's configuration (§5.2.4).
        private const ulong CapacityAt = 0;
        private const ulong SizeMaxAt = 8;
        private const ulong BlockSizeAt = 20;

        private const uint TypeIn = 0;
        private const uint TypeOut = 1;
        private const uint TypeFlush = 4;
        private const byte StatusOk = 0;
        private const byte StatusNone = 0xFF;           // no status a device gives

        private const int RequestQueue = 0;
        private const int QueueSize = 4;                // a request takes 3
        private const uint SectorBytes = 512;           // the protocol's unit, whatever the block size
        private const int DataBytes = 128 * 1024;

        // The header and the status byte, on cache lines of their own.
        private const int HeaderBytes = 16;
        private const int StatusAt = 256;
        private const int ControlBytes = 512;

        private readonly DmaBuffer _data;
        private readonly VirtioPciDevice _device;
        private readonly DmaBuffer _ring;
        private readonly DmaBuffer _control;
        private readonly CompletionWait _wait;
        private readonly ushort _vector;
        private readonly Func<bool> _isTaken;
        private Virtqueue? _queue;
        private ulong _features;
        private uint _written;
        private bool _isDead;

        private VirtioDisk(VirtioPciDevice device, DmaBuffer ring, DmaBuffer control, DmaBuffer data, ushort vector, CompletionWait wait)
        {
            _device = device;
            _ring = ring;
            _control = control;
            _data = data;
            _vector = vector;
            _wait = wait;
            _isTaken = () => _queue!.TryTake(out _, out _written) || _queue.IsBroken;
        }

        public ulong Blocks { get; private set; }

        public uint BlockBytes { get; private set; }

        public uint MaxBlocks { get; private set; }

        public bool IsReadOnly => (_features & FeatureReadOnly) != 0;

        public Span<byte> Data => _data.Span;

        public Gate Gate { get; } = new Gate();

        /// <summary>
        /// Brings the disk up with DMA memory from <paramref name="allocate"/> (null when it has none), interrupting through
        /// <paramref name="vector"/>. <see cref="Status.NotImplemented"/> for a block size or capacity that cannot be served.
        /// </summary>
        public static Status Open(VirtioPciDevice device, Func<int, DmaBuffer?> allocate, ushort vector, CompletionWait wait, out VirtioDisk? disk)
        {
            disk = null;
            var ring = allocate(Virtqueue.BytesFor(QueueSize));
            var control = allocate(ControlBytes);
            var data = allocate(DataBytes);
            if (ring == null || control == null || data == null)
                return Status.QuotaExceeded;
            var opened = new VirtioDisk(device, ring, control, data, vector, wait);
            var status = opened.BringUp();
            if (status == Status.Ok)
                status = opened.ReadGeometry();
            if (status == Status.Ok)
                disk = opened;
            return status;
        }

        public Status Read(ulong block, uint count) => Request(TypeIn, block, count, DiskLimits.RequestMilliseconds);

        public Status Write(ulong block, uint count) => Request(TypeOut, block, count, DiskLimits.RequestMilliseconds);

        // Without the feature every finished write is on the medium already (§5.2.5.1).
        public Status Flush() => (_features & FeatureFlush) == 0 ? Status.Ok : Request(TypeFlush, 0, 0, DiskLimits.FlushMilliseconds);

        public void Cancel() => _wait.Cancel();

        /// <summary>After a sleep (#109), while no request can come. A disk that does not come back as it was refuses everything.</summary>
        public Status Restart()
        {
            var blocks = Blocks;
            var blockBytes = BlockBytes;
            var status = BringUp();
            if (status == Status.Ok)
                status = ReadGeometry();
            if (status == Status.Ok && (Blocks != blocks || BlockBytes != blockBytes))
                status = Status.DeviceRemoved;
            _isDead = status != Status.Ok;
            return status;
        }

        private Status BringUp()
        {
            _queue = null;
            var status = _device.Negotiate(FeatureSizeMax | FeatureReadOnly | FeatureBlockSize | FeatureFlush, out var features);
            if (status == Status.Ok)
                status = Virtqueue.Create(_ring, QueueSize, out _queue);
            if (status == Status.Ok)
                status = _device.EnableQueue(RequestQueue, _queue!, _vector);
            if (status != Status.Ok)
                return status;
            // A device that comes back as another one is not the disk its clients know.
            if (Blocks != 0 && features != _features)
                return Status.DeviceRemoved;
            _features = features;
            _device.Start();
            return Status.Ok;
        }

        private Status ReadGeometry()
        {
            if (!_device.TryReadConfig64(CapacityAt, out var sectors))
                return Status.InvalidArgument;
            var blockBytes = SectorBytes;
            if ((_features & FeatureBlockSize) != 0 && !_device.TryReadConfig32(BlockSizeAt, out blockBytes))
                return Status.InvalidArgument;
            uint most = DataBytes;
            if ((_features & FeatureSizeMax) != 0)
            {
                if (!_device.TryReadConfig32(SizeMaxAt, out var segment))
                    return Status.InvalidArgument;
                most = segment < most ? segment : most;     // the data is one segment
            }

            if (!DiskLimits.IsBlockSize(blockBytes) || most < blockBytes || sectors > ulong.MaxValue / SectorBytes)
                return Status.NotImplemented;
            BlockBytes = blockBytes;
            Blocks = sectors / (blockBytes / SectorBytes);
            MaxBlocks = most / blockBytes;
            return Blocks == 0 ? Status.NotImplemented : Status.Ok;
        }

        private Status Request(uint type, ulong block, uint count, int milliseconds)
        {
            if (_isDead)
                return Status.DeviceError;
            var bytes = count * BlockBytes;
            _control.Write32(0, type);
            _control.Write32(4, 0);
            _control.Write64(8, block * (BlockBytes / SectorBytes));
            _control.Span[StatusAt] = StatusNone;
            _control.SyncForDevice();
            Span<VirtqueueSegment> segments = new VirtqueueSegment[bytes == 0 ? 2 : 3];
            segments[0] = new VirtqueueSegment(_control.PhysicalAddress, HeaderBytes, false);
            if (bytes != 0)
            {
                _data.SyncForDevice(0, (int)bytes);
                segments[1] = new VirtqueueSegment(_data.PhysicalAddress, bytes, type == TypeIn);
            }

            segments[segments.Length - 1] = new VirtqueueSegment(_control.PhysicalAddress + StatusAt, 1, true);
            var status = _queue!.Add(segments, out _);
            if (status != Status.Ok)
                return Status.DeviceError;
            if (_queue.Publish())
                _device.Notify(RequestQueue);
            status = _wait.Until(_isTaken, milliseconds);
            if (status == Status.DeviceRemoved)
                return status;
            if (status != Status.Ok || _queue.IsBroken)
            {
                Debug.Print(status == Status.Ok ? "the disk broke its queue's rules; resetting it" : "the disk did not answer; resetting it");
                _isDead = BringUp() != Status.Ok;
                return status == Status.Ok ? Status.DeviceError : status;
            }

            _control.SyncForCpu(StatusAt, 1);
            if (_control.Span[StatusAt] != StatusOk)
                return Status.DeviceError;
            if (type != TypeIn)
                return Status.Ok;
            // What it did not write is from an earlier request.
            if (_written < bytes + 1)
                return Status.DeviceError;
            _data.SyncForCpu(0, (int)bytes);
            return Status.Ok;
        }
    }
}
