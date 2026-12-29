#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Drivers.Net;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A network card's driver (#86), as the stack sends to it and hears from it. Used under the lock around the stack.</summary>
    internal sealed class CardLink : ILink
    {
        private const int BatchPages = INetDevice.MaxBatchBytes / PageBuffer.PageBytes;
        private const int BatchesToFill = 8;
        private const int MostSending = 8;
        private const int MostAtOnce = 16;                  // batches, before others have their turn
        private const int LongestFrame = 2048;

        private readonly INetDevice _device;
        private readonly PacketPool _packets;
        private readonly Func<ulong> _clock;
        private readonly byte[] _frame = new byte[LongestFrame];
        private readonly Stack<NetBatch> _free = new Stack<NetBatch>();
        private NetBatch? _filling;
        private int _sending;
        private int _receiving;

        public CardLink(INetDevice device, NetOffloads offloads, PacketPool packets, Func<ulong> clock)
        {
            Offloads = offloads;
            _clock = clock;
            _device = device;
            _packets = packets;
        }

        public NetOffloads Offloads { get; }

        /// <summary>The card or its driver is gone; a driver that starts again is another card.</summary>
        public bool IsGone { get; private set; }

        public void Send(Packet packet)
        {
            var bytes = packet.Content;
            var flags = (packet.NeedsChecksum ? NetFrameFlags.NeedsChecksum : NetFrameFlags.None)
                | (packet.SegmentBytes == 0 ? NetFrameFlags.None : Ethernet.TypeOf(bytes) == Ethernet.Ipv4 ? NetFrameFlags.Segment4 : NetFrameFlags.Segment6);
            var frame = packet.NeedsChecksum ? new NetFrame(bytes.Length, flags, packet.ChecksumStart, packet.ChecksumOffset, packet.SegmentBytes) : new NetFrame(bytes.Length);
            for (var isAgain = false; !IsGone; isAgain = true)
            {
                _filling ??= TakeFree();
                if (_filling == null || _filling.TryAdd(bytes, frame) || isAgain)
                    break;
                Flush();
            }

            _packets.Return(packet);
        }

        /// <summary>
        /// Hands the driver what was sent since the last time. While it has enough to do, that waits for the next time and gathers more: many frames
        /// in few batches, and none is lost before it is on the cable.
        /// </summary>
        public void Flush()
        {
            if (_filling == null || _filling.Count == 0 || _sending >= MostSending)
                return;
            var frames = (uint)_filling.Count;
            var memory = _filling.Detach();
            _filling = null;
            if (Give(_device.Send(memory, frames), memory))
                _sending++;
        }

        /// <summary>Gives the driver memory for what arrives, as far as it has too little; also what it refused before (#181).</summary>
        public void Provide()
        {
            while (_receiving < BatchesToFill && !IsGone)
            {
                var batch = NetBatch.Allocate(BatchPages, out _);
                if (batch == null || !GiveToFill(batch))
                    return;
            }
        }

        /// <summary>Gives the stack what arrived; false when there may be more.</summary>
        public bool Pull(NetworkStack stack, NetInterface card)
        {
            // It is asked every time, as one signal stands for everything.
            if (_device.GetLink(out var isUp, out _) != Status.Ok)
            {
                IsGone = true;
                return true;
            }

            stack.SetLink(card, isUp, _clock());
            Provide();
            for (var i = 0; i < MostAtOnce; i++)
            {
                var status = _device.NextEnded(out var kind, out var frames, out var memory);
                if (status != Status.Ok)
                {
                    IsGone |= status != Status.WouldBlock;
                    return true;
                }

                var batch = NetBatch.Open(memory, kind == NetBatchKind.Received ? frames : 0, out _);
                if (kind == NetBatchKind.Sent)
                    _sending--;
                else
                    _receiving--;
                if (batch == null)
                    continue;
                if (kind == NetBatchKind.Sent)
                {
                    batch.Clear();
                    _free.Push(batch);
                    continue;
                }

                var now = _clock();
                for (var at = 0; at < batch.Count; at++)
                {
                    if (batch.TryRead(at, _frame, out var frame))
                        stack.Receive(card, _frame.AsSpan(0, frame.Length), (frame.Flags & NetFrameFlags.ChecksumIsGood) != 0, now);
                }

                GiveToFill(batch);
            }

            return false;
        }

        public void Close()
        {
            IsGone = true;
            _filling?.Close();
            _filling = null;
            while (_free.TryPop(out var batch))
                batch!.Close();
        }

        private NetBatch? TakeFree() => _free.TryPop(out var batch) ? batch : NetBatch.Allocate(BatchPages, out _);

        private bool GiveToFill(NetBatch batch)
        {
            var memory = batch.Detach();
            var isTaken = Give(_device.Receive(memory), memory);
            _receiving += isTaken ? 1 : 0;
            return isTaken;
        }

        // Memory that did not reach the driver is still here; otherwise closing it does nothing.
        private bool Give(Status status, MemoryObject memory)
        {
            if (status != Status.Ok)
                memory.Close();
            IsGone |= status is Status.PeerDied or Status.InvalidHandle or Status.DeviceRemoved;
            return status == Status.Ok;
        }
    }
}
