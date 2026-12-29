#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Drivers.Block;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Net
{
    /// <summary>
    /// A driver's side of an <see cref="INetDevice"/> (#86). The client's calls come on the server's thread; the driver's own thread takes the frames to
    /// send with <see cref="TryTake"/>, and hands in what arrived with <see cref="Received"/> and <see cref="EndReceiving"/>. All the memory
    /// for frames is the client's.
    /// </summary>
    internal sealed class NetSession : INetDevice
    {
        /// <summary>The longest frame that a card is to cut into segments.</summary>
        public const int MaxLongFrameBytes = INetDevice.MaxBatchBytes - (INetDevice.MaxFrames * 16);

        // A VLAN's tag comes on top of the MTU.
        private const int TagBytes = 4;

        private readonly Gate _gate = new Gate();
        private readonly ulong _address;
        private readonly int _mtu;
        private readonly NetOffloads _offloads;
        private readonly Action _wake;
        private readonly Queue<NetBatch> _toSend = new Queue<NetBatch>();
        private readonly Queue<NetBatch> _toFill = new Queue<NetBatch>();
        private readonly Queue<Ended> _ended = new Queue<Ended>();
        private Notification _changed;
        private ulong _bits;
        private int _next;                      // the frame of the first of _toSend that comes next
        private int _taken;                     // of those before it, the ones that were in order
        private int _sending;                   // handed in and not taken back
        private int _receiving;
        private int _unfetched;                 // batches with received frames in _ended
        private bool _isDue;                    // the one that is being filled comes after those
        private bool _isUp;
        private ulong _bitsPerSecond;
        private bool _isGone;

        /// <param name="wake">Called when there is something to send, from another thread.</param>
        public NetSession(ulong address, int mtu, NetOffloads offloads, Action wake)
        {
            _address = address;
            _mtu = mtu;
            _offloads = offloads;
            _wake = wake;
        }

        /// <summary>Frames that arrived while there was no memory for them.</summary>
        public ulong Dropped { get; private set; }

        /// <summary>Frames to be sent that were not well-formed.</summary>
        public ulong Refused { get; private set; }

        /// <summary>What <see cref="TryTake"/> needs room for.</summary>
        public int MostBytes => (_offloads & (NetOffloads.Segment4 | NetOffloads.Segment6)) != 0 ? MaxLongFrameBytes : FrameBytes;

        private int FrameBytes => _mtu + NetBatch.EthernetHeaderBytes + TagBytes;

        public Status Open(Notification changed, ulong bits, out ulong address, out uint mtu, out NetOffloads offloads)
        {
            address = _address;
            mtu = (uint)_mtu;
            offloads = _offloads;
            _gate.Enter();
            var status = _isGone ? Status.DeviceRemoved : !changed.IsValid || bits == 0 ? Status.InvalidArgument : Status.Ok;
            var unused = status == Status.Ok ? _changed : changed;
            if (status == Status.Ok)
            {
                Empty();
                _changed = changed;
                _bits = bits;
            }

            _gate.Exit();
            if (unused.IsValid)
                unused.Close();
            return status;
        }

        public Status GetLink(out bool isUp, out ulong bitsPerSecond)
        {
            _gate.Enter();
            isUp = _isUp;
            bitsPerSecond = _bitsPerSecond;
            var status = Check();
            _gate.Exit();
            return status;
        }

        public Status Send(MemoryObject batch, uint frames)
        {
            var status = HandIn(batch, frames, _toSend, ref _sending);
            if (status == Status.Ok)
                _wake();
            return status;
        }

        public Status Receive(MemoryObject batch) => HandIn(batch, 0, _toFill, ref _receiving);

        public Status NextEnded(out NetBatchKind kind, out uint frames, out MemoryObject batch)
        {
            kind = NetBatchKind.None;
            frames = 0;
            batch = default;
            _gate.Enter();
            var status = Check();
            if (status == Status.Ok && _ended.Count == 0 && _isDue)
                EndFilling();
            if (status == Status.Ok && _ended.Count == 0)
                status = Status.WouldBlock;
            if (status == Status.Ok)
            {
                var next = _ended.Dequeue();
                kind = next.Kind;
                frames = (uint)next.Frames;
                batch = next.Batch.Detach();
                if (kind == NetBatchKind.Sent)
                    _sending--;
                else
                {
                    _receiving--;
                    _unfetched--;
                }
            }

            _gate.Exit();
            // When the reply cannot move it to the caller it goes, instead of filling this process's table.
            if (batch.IsValid)
                IpcServer.ReleaseAfterReply(batch.Handle);
            return status;
        }

        /// <summary>
        /// The next frame to be sent, copied to <paramref name="into"/>, which has <see cref="MostBytes"/>. It asks for nothing that was not offered. To be
        /// called when the card has room for it: what is not taken waits.
        /// </summary>
        public bool TryTake(Span<byte> into, out NetFrame frame)
        {
            frame = default;
            var isTaken = false;
            var hasEnded = false;
            _gate.Enter();
            while (!isTaken && _toSend.Count != 0)
            {
                var batch = _toSend.Peek();
                if (_next < batch.Count)
                {
                    isTaken = batch.TryRead(_next++, into, out frame) && IsInOrder(frame);
                    _taken += isTaken ? 1 : 0;
                    Refused += isTaken ? 0UL : 1UL;
                }

                if (_next < batch.Count)
                    continue;
                _toSend.Dequeue();
                _ended.Enqueue(new Ended(NetBatchKind.Sent, batch, _taken));
                _next = _taken = 0;
                hasEnded = true;
            }

            if (hasEnded)
                Tell();
            _gate.Exit();
            return isTaken;
        }

        /// <summary>A frame that arrived. The client hears of it when its batch is full, or at <see cref="EndReceiving"/>.</summary>
        public void Received(ReadOnlySpan<byte> bytes, NetFrameFlags flags = NetFrameFlags.None)
        {
            var frame = new NetFrame(bytes.Length, flags & NetFrameFlags.ChecksumIsGood);
            _gate.Enter();
            var isStored = _toFill.Count != 0 && _toFill.Peek().TryAdd(bytes, frame);
            // One that does not fit an empty batch fits none of that size.
            if (!isStored && _toFill.Count != 0 && _toFill.Peek().Count != 0)
            {
                EndFilling();
                isStored = _toFill.Count != 0 && _toFill.Peek().TryAdd(bytes, frame);
            }

            Dropped += isStored ? 0UL : 1UL;
            _gate.Exit();
        }

        /// <summary>
        /// For now nothing more arrives: the client gets what there is. While it still has others to fetch the batch goes on being filled, or a
        /// client that is slow for a moment would soon have no memory left, all of it nearly empty.
        /// </summary>
        public void EndReceiving()
        {
            _gate.Enter();
            if (_toFill.Count != 0 && _toFill.Peek().Count != 0)
            {
                _isDue = true;
                if (_unfetched == 0)
                    EndFilling();
            }

            _gate.Exit();
        }

        public void SetLink(bool isUp, ulong bitsPerSecond)
        {
            _gate.Enter();
            var speed = isUp ? bitsPerSecond : 0;
            var isNew = _isUp != isUp || _bitsPerSecond != speed;
            _isUp = isUp;
            _bitsPerSecond = speed;
            if (isNew)
                Tell();
            _gate.Exit();
        }

        /// <summary>The card is gone, for good.</summary>
        public void Stop()
        {
            _gate.Enter();
            _isGone = true;
            Empty();
            Tell();
            var changed = _changed;
            _changed = default;
            _gate.Exit();
            if (changed.IsValid)
                changed.Close();
        }

        private Status HandIn(MemoryObject memory, uint frames, Queue<NetBatch> queue, ref int count)
        {
            // This process could not pay for it, so it stayed with the client.
            if (!memory.IsValid)
                return Status.QuotaExceeded;
            var batch = NetBatch.Open(memory, frames, out var status);
            if (batch == null)
                return status;
            _gate.Enter();
            status = Check();
            if (status == Status.Ok && count == INetDevice.MaxBatches)
                status = Status.WouldBlock;
            if (status == Status.Ok)
            {
                queue.Enqueue(batch);
                count++;
            }

            _gate.Exit();
            if (status != Status.Ok)
                batch.Close();
            return status;
        }

        private bool IsInOrder(NetFrame frame)
        {
            var flags = frame.Flags;
            var isLong = (flags & (NetFrameFlags.Segment4 | NetFrameFlags.Segment6)) != 0;
            if ((flags & ~(NetFrameFlags.NeedsChecksum | NetFrameFlags.Segment4 | NetFrameFlags.Segment6)) != 0 || (!isLong && frame.Length > FrameBytes))
                return false;
            if ((flags & NetFrameFlags.NeedsChecksum) == 0)
                return !isLong;
            if ((_offloads & NetOffloads.SendChecksum) == 0 || frame.ChecksumStart < NetBatch.EthernetHeaderBytes
                || frame.ChecksumStart + frame.ChecksumOffset + 2 > frame.Length)
                return false;
            var is4 = (flags & NetFrameFlags.Segment4) != 0;
            return !isLong || (is4 != ((flags & NetFrameFlags.Segment6) != 0) && (_offloads & (is4 ? NetOffloads.Segment4 : NetOffloads.Segment6)) != 0
                && frame.SegmentBytes > 0 && frame.SegmentBytes <= _mtu);
        }

        // The rest with the gate held.
        private Status Check() => _isGone ? Status.DeviceRemoved : !_changed.IsValid ? Status.InvalidArgument : Status.Ok;

        private void EndFilling()
        {
            var batch = _toFill.Dequeue();
            _isDue = false;
            _unfetched++;
            _ended.Enqueue(new Ended(NetBatchKind.Received, batch, batch.Count));
            Tell();
        }

        private void Tell()
        {
            if (_changed.IsValid)
                _changed.Signal(_bits);
        }

        private void Empty()
        {
            while (_toSend.Count != 0)
                _toSend.Dequeue().Close();
            while (_toFill.Count != 0)
                _toFill.Dequeue().Close();
            while (_ended.Count != 0)
                _ended.Dequeue().Batch.Close();
            _next = _taken = _sending = _receiving = _unfetched = 0;
            _isDue = false;
        }

        private sealed class Ended
        {
            public Ended(NetBatchKind kind, NetBatch batch, int frames)
            {
                Kind = kind;
                Batch = batch;
                Frames = frames;
            }

            public NetBatchKind Kind { get; }

            public NetBatch Batch { get; }

            public int Frames { get; }
        }
    }
}
