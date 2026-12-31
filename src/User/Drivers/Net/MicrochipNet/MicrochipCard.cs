#nullable enable
using System;
using DotOS.Abi;
using DotOS.Drivers.Usb;
using DotOS.Interfaces;

namespace DotOS.Drivers.Net.MicrochipNet
{
    /// <summary>
    /// A USB network chip of Microchip's (#134), which SMSC made before: registers behind USB requests, and frames with a head of the chip's own. The
    /// link is looked at once a second. The chip could tell of it, but what that takes is another thing in each.
    /// </summary>
    internal sealed class MicrochipCard : INetCard
    {
        private const byte EndpointType = 5;
        private const int BulkType = 2;
        private const int EndpointBytes = 7;

        private const int UsualMtu = 1500;
        private const int HeadBytes = 8;
        private const int TagBytes = 4;
        private const int MostFrame = UsualMtu + NetBatch.EthernetHeaderBytes + TagBytes;
        private const int LeastPacket = 64;

        // With a request that is all that the bus takes; a frame can need an empty transfer behind it.
        private const int Reads = 3;
        private const int MostSends = 4;
        private const int SendsForOne = 2;
        private const int MostEndsAtOnce = 32;
        private const ulong LookMilliseconds = 1_000;
        private const int MostFailedLooks = 3;
        private const ulong BitsPerMegabit = 1_000_000;

        // The memory beside the chip, when the board has one: the first byte says so, and the address is behind it.
        private const uint MemoryBusy = 1u << 31;
        private const uint MemoryTimeout = 1 << 10;
        private const uint MemoryData = 4;                      // from the command register
        private const byte MemoryMark = 0xA5;
        private const int AddressBytes = 6;
        private const ulong AddressMask = 0xFFFF_FFFF_FFFF;
        private const ulong SharedBit = 1;
        private const ulong LocalBit = 2;

        private readonly UsbLink _link;
        private readonly UsbBegun _begun;
        private readonly IChip _chip;
        private readonly byte[] _frame = new byte[HeadBytes + MostFrame];
        private byte _in;
        private byte _out;
        private int _outPacket;
        private int _sends;
        private int _unsent;
        private int _failedLooks;
        private ulong _lookedAt;
        private LinkState _state;

        private MicrochipCard(UsbLink link, IChip chip)
        {
            _link = link;
            _begun = new UsbBegun(link);
            _chip = chip;
        }

        public ulong Address { get; private set; }

        public int Mtu => UsualMtu;

        public NetOffloads Offloads => NetOffloads.None;

        // Without a link it may keep what it has: it has not stopped.
        public int Unsent => _state.Megabits != 0 ? _unsent : 0;

        /// <param name="address">What the firmware says it is, or 0.</param>
        /// <param name="random">For an address when there is no other.</param>
        public static Status Open(UsbLink link, ushort product, ulong address, Func<ulong> random, out MicrochipCard? card)
        {
            card = null;
            var registers = new ChipRegisters(link);
            var opened = new MicrochipCard(link, product == Lan7800.Product ? new Lan7800(registers) : new Lan9500(registers, link.Speed));
            if (!opened.FindEndpoints(link.Descriptors))
                return Status.InvalidArgument;
            var status = Status.Ok;
            if (!IsUsable(address))
                status = opened.ReadAddress(registers, out address);
            if (status != Status.Ok)
                return status;
            opened.Address = IsUsable(address) ? address : (random() & AddressMask & ~SharedBit) | LocalBit;
            status = opened.Restart();
            if (status == Status.Ok)
                card = opened;
            return status;
        }

        public Status Restart()
        {
            var status = _begun.EndAll(_in, _out);
            if (status != Status.Ok)
                return status;
            _sends = _unsent = _failedLooks = 0;
            _state = default;
            status = _chip.Start(Address);
            // A transfer that was given up leaves the two sides at different packets.
            if (status == Status.Ok)
                status = _link.ClearHalt(_in);
            if (status == Status.Ok)
                status = _link.ClearHalt(_out);
            for (var i = 0; i < Reads && status == Status.Ok; i++)
                status = _begun.Begin(UsbTransferKind.Read, _in, _chip.ReadBytes);
            _lookedAt = _link.Milliseconds - LookMilliseconds;
            return status;
        }

        public NetProgress Move(NetSession session)
        {
            var status = Status.Ok;
            var count = 0;
            var hasReceived = false;
            while (status == Status.Ok && count < MostEndsAtOnce && _begun.TryTake(out var ended, out var kind, out var frames))
            {
                count++;
                status = ended!.Result;
                if (kind == UsbTransferKind.Send)
                {
                    _sends--;
                    _unsent -= frames;
                }
                else if (status == Status.Ok)
                {
                    hasReceived = true;
                    var reader = new FrameReader(ended.Data, _chip.Layout);
                    while (reader.TryNext(out var frame))
                    {
                        if (frame.Length <= MostFrame)
                            session.Received(frame);
                    }

                    status = _begun.Begin(UsbTransferKind.Read, _in, _chip.ReadBytes);
                }
            }

            if (hasReceived)
                session.EndReceiving();
            if (status == Status.Ok && _link.Milliseconds - _lookedAt >= LookMilliseconds)
                status = Look();
            session.SetLink(_state.Megabits != 0, (ulong)_state.Megabits * BitsPerMegabit);
            if (status == Status.Ok)
                status = Send(session);
            if (status != Status.Ok || _link.IsOver)
                return NetProgress.Broken;
            return count == MostEndsAtOnce ? NetProgress.More : NetProgress.Idle;
        }

        // The memory of transfers is the bus's, and the bus gives up what a driver leaves.
        public void Stop()
        {
        }

        public static void Write32(Span<byte> into, int at, uint value)
        {
            for (var i = 0; i < 4; i++)
                into[at + i] = (byte)(value >> (i * 8));
        }

        // Not nobody's, and not that of several.
        private static bool IsUsable(ulong address) => address != 0 && address <= AddressMask && (address & SharedBit) == 0;

        // The first of each direction.
        private bool FindEndpoints(byte[] all)
        {
            for (var at = 0; at + 2 <= all.Length && all[at] >= 2 && at + all[at] <= all.Length; at += all[at])
            {
                if (all[at + 1] != EndpointType || all[at] < EndpointBytes || (all[at + 3] & 3) != BulkType)
                    continue;
                var address = all[at + 2];
                if ((address & 0x80) != 0 && _in == 0)
                {
                    _in = address;
                }
                else if ((address & 0x80) == 0 && _out == 0)
                {
                    _out = address;
                    _outPacket = (all[at + 4] | all[at + 5] << 8) & 0x7FF;
                }
            }

            return _in != 0 && _out != 0 && _outPacket >= LeastPacket;
        }

        // 0 when there is no such memory, or nothing in it.
        private Status ReadAddress(ChipRegisters registers, out ulong address)
        {
            address = 0;
            for (uint i = 0; i <= AddressBytes; i++)
            {
                var status = registers.Write(_chip.MemoryCommand, MemoryBusy | i);
                uint said = 0;
                if (status == Status.Ok)
                    status = registers.Await(_chip.MemoryCommand, MemoryBusy, 0, out said);
                // It gives up by itself when nothing answers.
                if (status == Status.Ok && (said & MemoryTimeout) != 0)
                    return Status.Ok;
                if (status == Status.Ok)
                    status = registers.Read(_chip.MemoryCommand + MemoryData, out said);
                if (status != Status.Ok)
                    return status;
                if (i == 0 && (byte)said != MemoryMark)
                    return Status.Ok;
                if (i != 0)
                    address |= (ulong)(byte)said << ((int)(i - 1) * 8);
            }

            return Status.Ok;
        }

        // One request that goes wrong is not the end of the link.
        private Status Look()
        {
            _lookedAt = _link.Milliseconds;
            var status = _chip.Phy.Look(out var now);
            if (status != Status.Ok)
                return _link.IsOver || ++_failedLooks == MostFailedLooks ? status : Status.Ok;
            _failedLooks = 0;
            if (now.IsSame(_state))
                return Status.Ok;
            status = _chip.Follow(now);
            _state = now;
            return status;
        }

        private Status Send(NetSession session)
        {
            var status = Status.Ok;
            while (status == Status.Ok && _sends + SendsForOne <= MostSends && session.TryTake(_frame.AsSpan(HeadBytes, MostFrame), out var frame))
            {
                // Without a link nobody would get it, and the client would wait for its memory.
                if (_state.Megabits == 0)
                    continue;
                _chip.WriteHead(_frame.AsSpan(0, HeadBytes), frame.Length);
                var bytes = HeadBytes + frame.Length;
                _unsent++;
                _sends++;
                status = _begun.Begin(UsbTransferKind.Send, _out, bytes, _frame.AsSpan(0, bytes), 1);
                // A transfer ends with a packet that is not full.
                if (status != Status.Ok || bytes % _outPacket != 0)
                    continue;
                _sends++;
                status = _begun.Begin(UsbTransferKind.Send, _out, 0);
            }

            return status;
        }
    }
}
