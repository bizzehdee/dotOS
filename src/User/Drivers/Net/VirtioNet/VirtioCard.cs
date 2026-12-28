#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Net.VirtioNet
{
    /// <summary>
    /// A virtio network card (#87; VIRTIO 1.2 §5.1) with one queue each way. Every frame has a header in front that says what is to be done to it,
    /// or was found of it. The device's memory is the driver's own: frames are copied.
    /// </summary>
    internal sealed class VirtioCard : INetCard
    {
        private const ulong FeatureChecksum = 1UL << 0;
        private const ulong FeatureGuestChecksum = 1UL << 1;
        private const ulong FeatureMtu = 1UL << 3;
        private const ulong FeatureAddress = 1UL << 5;
        private const ulong FeatureSegment4 = 1UL << 11;
        private const ulong FeatureSegment6 = 1UL << 12;
        private const ulong FeatureStatus = 1UL << 16;
        private const ulong Wanted = FeatureChecksum | FeatureGuestChecksum | FeatureMtu | FeatureAddress | FeatureSegment4 | FeatureSegment6 | FeatureStatus;

        // The device's configuration (§5.1.4): the address (6 bytes), the status (2), the number of queues (2) and the MTU (2).
        private const ulong AddressAt = 0;
        private const ulong StatusAt = 4;
        private const ulong MtuAt = 8;
        private const uint LinkIsUp = 1;

        // The header (§5.1.6).
        private const int HeaderBytes = 12;
        private const byte NeedsChecksum = 1;
        private const byte ChecksumIsValid = 2;
        private const byte SegmentNone = 0;
        private const byte SegmentTcp4 = 1;
        private const byte SegmentTcp6 = 4;

        private const int ReceiveQueue = 0;
        private const int SendQueue = 1;
        private const int MaxQueueSize = 128;
        private const int LeastQueueSize = 4;
        private const int PieceBytes = 2048;
        private const int UsualMtu = 1500;
        private const int LeastMtu = 68;
        private const int TagBytes = 4;
        private const int EthernetFrame = NetBatch.EthernetHeaderBytes + TagBytes;
        private const int MostMtu = PieceBytes - HeaderBytes - EthernetFrame;

        private readonly VirtioPciDevice _device;
        private readonly Func<int, DmaBuffer?> _allocate;
        private readonly ushort _vector;
        private readonly Side _receive = new Side(ReceiveQueue);
        private readonly Side _send = new Side(SendQueue);
        private byte[] _frame = new byte[0];
        private ulong _features;
        private int _most;                      // pieces that one frame may take

        private VirtioCard(VirtioPciDevice device, Func<int, DmaBuffer?> allocate, ushort vector)
        {
            _device = device;
            _allocate = allocate;
            _vector = vector;
        }

        public ulong Address { get; private set; }

        public int Mtu { get; private set; }

        public NetOffloads Offloads { get; private set; }

        public int Unsent { get; private set; }

        /// <summary>
        /// Brings the card up with DMA memory from <paramref name="allocate"/> (null when it has none), interrupting through <paramref name="vector"/>.
        /// </summary>
        /// <param name="ownAddress">For a card that has no address of its own.</param>
        public static Status Open(VirtioPciDevice device, Func<int, DmaBuffer?> allocate, ushort vector, ulong ownAddress, out VirtioCard? card)
        {
            card = null;
            var opened = new VirtioCard(device, allocate, vector) { Address = ownAddress };
            var status = opened.Restart();
            if (status == Status.Ok)
                card = opened;
            return status;
        }

        public Status Restart()
        {
            var status = _device.Negotiate(Wanted, out var features);
            if (status != Status.Ok)
                return status;
            // One that comes back as another is not the card that the client knows.
            if (Mtu != 0 && features != _features)
                return Status.DeviceRemoved;
            _features = features;
            if (Mtu == 0)
                status = Describe();
            if (status == Status.Ok)
                status = SetUp(_receive);
            if (status == Status.Ok)
                status = SetUp(_send);
            if (status == Status.Ok && _vector != VirtioPciDevice.NoVector)
                status = _device.InterruptOnChange(_vector);
            if (status != Status.Ok)
                return status;
            Offer();
            Unsent = 0;
            _device.Start();
            for (var i = 0; i < _receive.Queue!.Size; i++)
                GiveOne();
            Publish(_receive);
            return Status.Ok;
        }

        public NetProgress Move(NetSession session)
        {
            session.SetLink(ReadLink(), 0);
            Send(session);
            var isMore = Receive(session);
            if (_send.Queue!.IsBroken || _receive.Queue!.IsBroken || _device.IsUnusable)
                return NetProgress.Broken;
            return isMore ? NetProgress.More : NetProgress.Idle;
        }

        public void Stop() => _device.Reset();

        private Status Describe()
        {
            if ((_features & FeatureAddress) != 0)
            {
                if (!_device.TryReadConfig32(AddressAt, out var low) || !_device.TryReadConfig32(AddressAt + 4, out var high))
                    return Status.InvalidArgument;
                Address = low | (ulong)(high & 0xFFFF) << 32;
            }

            uint mtu = UsualMtu;
            if ((_features & FeatureMtu) != 0)
            {
                if (!_device.TryReadConfig32(MtuAt, out mtu))
                    return Status.InvalidArgument;
                mtu >>= 16;
            }

            if (mtu < LeastMtu || mtu > MostMtu)
                return Status.NotImplemented;
            Mtu = (int)mtu;
            return Status.Ok;
        }

        private void Offer()
        {
            if ((_features & FeatureChecksum) != 0)
            {
                Offloads = NetOffloads.SendChecksum;
                // A frame that is to be cut takes many pieces; a small queue would send one at a time.
                if (_send.Queue!.Size == MaxQueueSize)
                {
                    Offloads |= ((_features & FeatureSegment4) != 0 ? NetOffloads.Segment4 : NetOffloads.None)
                        | ((_features & FeatureSegment6) != 0 ? NetOffloads.Segment6 : NetOffloads.None);
                }
            }

            if ((_features & FeatureGuestChecksum) != 0)
                Offloads |= NetOffloads.ReceiveChecksum;
            var most = (Offloads & (NetOffloads.Segment4 | NetOffloads.Segment6)) != 0 ? NetSession.MaxLongFrameBytes : Mtu + EthernetFrame;
            _most = PiecesFor(most);
            if (_frame.Length != most)
                _frame = new byte[most];
        }

        private static int PiecesFor(int bytes) => (HeaderBytes + bytes + PieceBytes - 1) / PieceBytes;

        // The memory stays when the card is started again: it was reset, and holds none of it.
        private Status SetUp(Side side)
        {
            var size = MaxQueueSize;
            var most = _device.MaxQueueSize(side.Index);
            while (size > most)
                size >>= 1;
            if (size < LeastQueueSize)
                return Status.NotImplemented;
            if (side.Ring != null && side.Queue!.Size != size)
                return Status.DeviceRemoved;
            side.Ring ??= _allocate(Virtqueue.BytesFor(size));
            side.Data ??= _allocate(size * PieceBytes);
            if (side.Ring == null || side.Data == null)
                return Status.QuotaExceeded;
            var status = Virtqueue.Create(side.Ring, size, out var queue);
            if (status != Status.Ok)
                return status;
            side.Reset(queue!);
            return _device.EnableQueue(side.Index, queue!, _vector);
        }

        private bool ReadLink() => (_features & FeatureStatus) == 0 || (_device.TryReadConfig32(StatusAt, out var status) && (status >> 16 & LinkIsUp) != 0);

        private void Send(NetSession session)
        {
            var queue = _send.Queue!;
            while (queue.TryTake(out var request, out _))
            {
                _send.Release(request);
                Unsent--;
            }

            while (!queue.IsBroken && _send.Free >= _most && queue.Free >= _most && session.TryTake(_frame, out var frame))
                Put(frame);
            Publish(_send);
        }

        private void Put(NetFrame frame)
        {
            Span<byte> header = new byte[HeaderBytes];
            header[0] = (frame.Flags & NetFrameFlags.NeedsChecksum) != 0 ? NeedsChecksum : (byte)0;
            header[1] = (frame.Flags & NetFrameFlags.Segment4) != 0 ? SegmentTcp4 : (frame.Flags & NetFrameFlags.Segment6) != 0 ? SegmentTcp6 : SegmentNone;
            if (header[1] != SegmentNone)
            {
                Write16(header, 2, HeaderLength(frame));
                Write16(header, 4, frame.SegmentBytes);
            }

            if (header[0] != 0)
            {
                Write16(header, 6, frame.ChecksumStart);
                Write16(header, 8, frame.ChecksumOffset);
            }

            var segments = new VirtqueueSegment[PiecesFor(frame.Length)];
            var pieces = new int[segments.Length];
            var at = 0;
            for (var i = 0; i < pieces.Length; i++)
            {
                pieces[i] = _send.Take();
                var start = pieces[i] * PieceBytes;
                var into = _send.Data!.Span.Slice(start, PieceBytes);
                var before = i == 0 ? HeaderBytes : 0;
                if (i == 0)
                    header.CopyTo(into);
                var count = frame.Length - at < PieceBytes - before ? frame.Length - at : PieceBytes - before;
                _frame.AsSpan(at, count).CopyTo(into.Slice(before));
                at += count;
                _send.Data.SyncForDevice(start, before + count);
                segments[i] = new VirtqueueSegment(_send.Data.PhysicalAddress + (ulong)start, (uint)(before + count), false);
            }

            // There is room: that was looked at before.
            if (_send.Queue!.Add(segments, out var request) != Status.Ok)
            {
                foreach (var piece in pieces)
                    _send.Return(piece);
                return;
            }

            _send.Hold(request, pieces);
            Unsent++;
        }

        // A hint of how much of a long frame is headers (§5.1.6.2): up to the end of TCP's, whose length is in its byte 12.
        private int HeaderLength(NetFrame frame)
        {
            var at = frame.ChecksumStart + 12;
            var length = frame.ChecksumStart + (at < frame.Length ? _frame[at] >> 4 : 0) * 4;
            return length < frame.Length ? length : frame.Length;
        }

        // At most a queue's worth, so that there is time to send as well.
        private bool Receive(NetSession session)
        {
            var queue = _receive.Queue!;
            var count = 0;
            while (count < queue.Size && queue.TryTake(out var request, out var written))
            {
                // Free again, but nobody takes it before GiveOne.
                var start = _receive.Release(request)[0] * PieceBytes;
                if (written >= HeaderBytes + NetBatch.EthernetHeaderBytes)
                {
                    _receive.Data!.SyncForCpu(start, (int)written);
                    var bytes = _receive.Data.Span.Slice(start, (int)written);
                    var flags = bytes[0];
                    // Long ones were not asked for. A checksum that is still to be filled in is of a frame that never was on a wire.
                    if (bytes[1] == SegmentNone)
                        session.Received(bytes.Slice(HeaderBytes), (flags & (NeedsChecksum | ChecksumIsValid)) != 0 ? NetFrameFlags.ChecksumIsGood : NetFrameFlags.None);
                }

                GiveOne();
                count++;
            }

            Publish(_receive);
            if (count != 0)
                session.EndReceiving();
            return count == queue.Size;
        }

        private void GiveOne()
        {
            var piece = _receive.Take();
            var start = piece * PieceBytes;
            _receive.Data!.SyncForDevice(start, PieceBytes);
            Span<VirtqueueSegment> segments = new VirtqueueSegment[1];
            segments[0] = new VirtqueueSegment(_receive.Data.PhysicalAddress + (ulong)start, PieceBytes, true);
            if (_receive.Queue!.Add(segments, out var request) == Status.Ok)
                _receive.Hold(request, new[] { piece });
        }

        private void Publish(Side side)
        {
            if (side.Queue!.Publish())
                _device.Notify(side.Index);
        }

        private static void Write16(Span<byte> into, int at, int value)
        {
            into[at] = (byte)value;
            into[at + 1] = (byte)(value >> 8);
        }

        /// <summary>A queue, its memory in pieces, and which request has which of them.</summary>
        private sealed class Side
        {
            private int[] _free = new int[0];
            private int[][] _held = new int[0][];

            public Side(int index) => Index = index;

            public int Index { get; }

            public DmaBuffer? Ring { get; set; }

            public DmaBuffer? Data { get; set; }

            public Virtqueue? Queue { get; private set; }

            /// <summary>Pieces that no request has.</summary>
            public int Free { get; private set; }

            public void Reset(Virtqueue queue)
            {
                Queue = queue;
                Free = queue.Size;
                _free = new int[Free];
                _held = new int[Free][];
                for (var i = 0; i < Free; i++)
                    _free[i] = i;
            }

            public int Take() => _free[--Free];

            public void Return(int piece) => _free[Free++] = piece;

            public void Hold(int request, int[] pieces) => _held[request] = pieces;

            public int[] Release(int request)
            {
                var pieces = _held[request];
                foreach (var piece in pieces)
                    Return(piece);
                return pieces;
            }
        }
    }
}
