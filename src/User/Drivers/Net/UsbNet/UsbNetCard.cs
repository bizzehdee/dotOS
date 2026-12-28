#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Drivers.Usb;
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Net.UsbNet
{
    /// <summary>
    /// A USB network adapter of the class ECM, which has a transfer for each frame, or NCM, with a block of them (#87). It is one interface for
    /// the requests and one for the frames, which the bus hands over together.
    /// </summary>
    internal sealed class UsbNetCard : INetCard
    {
        // Requests (USB 2.0 §9.4, ECM 1.2 §6.2, NCM 1.0 §6.2).
        private const byte ToInterface = 0x01;
        private const byte SetInterface = 11;
        private const byte FromDevice = 0x80;
        private const byte GetDescriptor = 6;
        private const uint StringType = 3 << 8;
        private const uint EnglishLanguage = 0x0409;
        private const byte ToClass = 0x21;
        private const byte FromClass = 0xA1;
        private const byte SetPacketFilter = 0x43;
        private const uint WantedPackets = 1 << 1 | 1 << 2 | 1 << 3;    // all multicast, its own, broadcast
        private const byte GetBlockParameters = 0x80;
        private const byte SetBlockInputSize = 0x86;
        private const int CanFilter = 1;

        // Notices (CDC 1.2 §6.3).
        private const byte ConnectionNotice = 0x00;
        private const byte SpeedNotice = 0x2A;
        private const int NoticeHeadBytes = 8;
        private const int MostNoticeBytes = 64;
        private const int UsualNoticeBytes = 16;
        private const int MostNoticeErrors = 3;

        private const int AddressDigits = 12;
        private const int UsualMtu = 1500;
        private const int LeastMtu = 68;
        private const int TagBytes = 4;
        private const int MostFrame = UsualMtu + NetBatch.EthernetHeaderBytes + TagBytes;
        private const int LeastFrame = 60;
        private const int FrameTransferBytes = 2048;
        private const int LeastBlockBytes = 2048;

        // With a request and the notices that is all that the bus takes; a frame can need an empty transfer behind it.
        private const int Reads = 2;
        private const int MostSends = 4;
        private const int SendsForOne = 2;
        private const int MostEndsAtOnce = 32;
        private const int EndMilliseconds = 5_000;
        private const int WaitMilliseconds = 100;

        private readonly UsbLink _link;
        private readonly UsbNetFunction _function;
        private readonly Dictionary<ulong, Pending> _pending = new Dictionary<ulong, Pending>();
        private readonly byte[] _frame = new byte[MostFrame];
        private readonly byte[] _notice = new byte[MostNoticeBytes];
        private BlockWriter? _writer;
        private int _readBytes = FrameTransferBytes;
        private int _sends;
        private int _unsent;
        private int _noticeLength;
        private int _noticeErrors;
        private bool _isUp;
        private ulong _bitsPerSecond;

        private UsbNetCard(UsbLink link, UsbNetFunction function)
        {
            _link = link;
            _function = function;
            Mtu = function.MostFrame - NetBatch.EthernetHeaderBytes < UsualMtu ? function.MostFrame - NetBatch.EthernetHeaderBytes : UsualMtu;
        }

        private enum Kind
        {
            Read,
            Send,
            Notice,
        }

        public ulong Address { get; private set; }

        public int Mtu { get; }

        public NetOffloads Offloads => NetOffloads.None;

        // Without a link it may keep what it has: it has not stopped.
        public int Unsent => _isUp ? _unsent : 0;

        public static Status Open(UsbLink link, out UsbNetCard? card)
        {
            card = null;
            var function = UsbNetFunction.Read(link.Descriptors);
            if (function == null)
                return Status.InvalidArgument;
            var opened = new UsbNetCard(link, function);
            if (opened.Mtu < LeastMtu)
                return Status.NotImplemented;
            var status = opened.ReadAddress();
            if (status == Status.Ok)
                status = opened.Restart();
            if (status == Status.Ok)
                card = opened;
            return status;
        }

        public Status Restart()
        {
            var status = EndAll();
            // This is how it is reset (ECM 1.2 §3.3, NCM 1.0 §7.2): it moves nothing in its first setting, where it also takes how blocks are to be.
            if (status == Status.Ok && _function.Setting != 0)
                status = _link.Send(ToInterface, SetInterface, 0, _function.Data);
            if (status == Status.Ok && _function.HasBlocks)
                status = AgreeOnBlocks();
            if (status == Status.Ok && _function.Setting != 0)
                status = _link.Send(ToInterface, SetInterface, _function.Setting, _function.Data);
            // The device counts packets from the start now, and so has the controller to.
            if (status == Status.Ok)
                status = _link.ClearHalt(_function.In);
            if (status == Status.Ok)
                status = _link.ClearHalt(_function.Out);
            if (status == Status.Ok && (!_function.HasBlocks || (_function.Capabilities & CanFilter) != 0))
            {
                // One that refuses sends everything, or what it wants to.
                status = _link.Send(ToClass, SetPacketFilter, WantedPackets, _function.Control);
                status = _link.IsOver ? Status.DeviceRemoved : Status.Ok;
            }

            if (status != Status.Ok)
                return status;
            // Until it says otherwise: not every one does.
            _isUp = true;
            _noticeLength = _noticeErrors = 0;
            for (var i = 0; i < Reads && status == Status.Ok; i++)
                status = Begin(Kind.Read, _function.In, _readBytes, default, 0);
            return status == Status.Ok ? AskForNotice() : status;
        }

        public NetProgress Move(NetSession session)
        {
            var status = Status.Ok;
            var count = 0;
            var hasReceived = false;
            while (status == Status.Ok && count < MostEndsAtOnce && _link.TryTake(out var ended))
            {
                count++;
                // Of before it was started again.
                if (!_pending.TryGetValue(ended!.Transfer, out var pending))
                    continue;
                _pending.Remove(ended.Transfer);
                switch (pending.Kind)
                {
                    case Kind.Send:
                        _sends--;
                        _unsent -= pending.Frames;
                        status = ended.Result;
                        break;
                    case Kind.Notice:
                        status = TakeNotice(ended);
                        break;
                    default:
                        status = ended.Result;
                        if (status != Status.Ok)
                            break;
                        hasReceived = true;
                        Receive(session, ended.Data);
                        status = Begin(Kind.Read, _function.In, _readBytes, default, 0);
                        break;
                }
            }

            if (hasReceived)
                session.EndReceiving();
            session.SetLink(_isUp, _bitsPerSecond);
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

        private Status ReadAddress()
        {
            var language = EnglishLanguage;
            var status = _link.Read(FromDevice, GetDescriptor, StringType, 0, byte.MaxValue, out var said);
            if (status == Status.Ok && said.Length >= 4)
                language = (uint)(said[2] | said[3] << 8);
            if (_link.IsOver)
                return Status.DeviceRemoved;
            status = _link.Read(FromDevice, GetDescriptor, StringType | _function.AddressString, language, byte.MaxValue, out said);
            if (status != Status.Ok)
                return status;
            if (said.Length < 2 + (AddressDigits * 2))
                return Status.InvalidArgument;
            ulong address = 0;
            for (var i = 0; i < AddressDigits; i++)
            {
                var digit = said[3 + (i * 2)] == 0 ? DigitOf(said[2 + (i * 2)]) : -1;
                if (digit < 0)
                    return Status.InvalidArgument;
                // The first digit is the high one of the first byte, which is the lowest here.
                address |= (ulong)digit << ((i / 2 * 8) + (i % 2 == 0 ? 4 : 0));
            }

            // Nobody's, or that of several.
            if (address == 0 || (address & 1) != 0)
                return Status.InvalidArgument;
            Address = address;
            return Status.Ok;
        }

        private static int DigitOf(byte letter) => letter switch
        {
            >= (byte)'0' and <= (byte)'9' => letter - '0',
            >= (byte)'A' and <= (byte)'F' => letter - 'A' + 10,
            >= (byte)'a' and <= (byte)'f' => letter - 'a' + 10,
            _ => -1,
        };

        private Status AgreeOnBlocks()
        {
            var status = _link.Read(FromClass, GetBlockParameters, 0, _function.Control, BlockLimits.Bytes, out var said);
            if (status != Status.Ok)
                return status;
            if (said.Length < BlockLimits.Bytes)
                return Status.DeviceError;
            var limits = new BlockLimits(said);
            var writer = new BlockWriter(limits);
            if (limits.MostIn < LeastBlockBytes || !writer.HasRoom(MostFrame))
                return Status.NotImplemented;
            var most = limits.MostIn;
            if (most > BlockWriter.MostBytes)
            {
                var wanted = new byte[] { 0, BlockWriter.MostBytes >> 8, 0, 0 };
                if (_link.Send(ToClass, SetBlockInputSize, 0, _function.Control, wanted) == Status.Ok)
                    most = BlockWriter.MostBytes;
                if (_link.IsOver)
                    return Status.DeviceRemoved;
            }

            // Whole packets: one that is cut off is an error of the bus.
            var bytes = (most + (uint)_function.InPacket - 1) / (uint)_function.InPacket * (uint)_function.InPacket;
            if (most > IUsbInterface.MaxTransferBytes || bytes > IUsbInterface.MaxTransferBytes)
                return Status.NotImplemented;
            _readBytes = (int)bytes;
            _writer = writer;
            return Status.Ok;
        }

        // What was begun ends soon after it is given up.
        private Status EndAll()
        {
            if (_pending.Count != 0)
            {
                _link.GiveUp(_function.In);
                _link.GiveUp(_function.Out);
                if (_function.Notice != 0)
                    _link.GiveUp(_function.Notice);
            }

            var end = _link.Milliseconds + EndMilliseconds;
            while (_pending.Count != 0 && !_link.IsOver)
            {
                while (_link.TryTake(out var ended))
                    _pending.Remove(ended!.Transfer);
                if (_pending.Count == 0)
                    break;
                if (_link.Milliseconds >= end)
                    return Status.TimedOut;
                _link.Wait(WaitMilliseconds);
            }

            _pending.Clear();
            _sends = _unsent = 0;
            return _link.IsOver ? Status.DeviceRemoved : Status.Ok;
        }

        private Status Begin(Kind kind, byte endpoint, int bytes, ReadOnlySpan<byte> sent, int frames)
        {
            var status = _link.Begin(endpoint, bytes, sent, out var transfer);
            if (status == Status.Ok)
                _pending[transfer] = new Pending(kind, frames);
            return status;
        }

        private void Receive(NetSession session, ReadOnlySpan<byte> data)
        {
            if (!_function.HasBlocks)
            {
                // An empty one only ends the one before.
                if (data.Length is >= NetBatch.EthernetHeaderBytes and <= MostFrame)
                    session.Received(data);
                return;
            }

            var reader = new BlockReader(data);
            while (reader.TryNext(out var at, out var length))
            {
                if (length <= MostFrame)
                    session.Received(data.Slice(at, length));
            }
        }

        private Status Send(NetSession session)
        {
            var status = Status.Ok;
            while (status == Status.Ok && _sends + SendsForOne <= MostSends && Take(session, out var length))
            {
                // Without a link nobody would get it, and the client would wait for its memory.
                if (!_isUp)
                    continue;
                status = _writer == null ? SendFrame(length) : SendBlock(session, length);
            }

            return status;
        }

        // Filled up to the least that there is on a wire, so that no device has to.
        private bool Take(NetSession session, out int length)
        {
            var isTaken = session.TryTake(_frame, out var frame);
            length = frame.Length;
            if (isTaken && length < LeastFrame)
            {
                _frame.AsSpan(length, LeastFrame - length).Clear();
                length = LeastFrame;
            }

            return isTaken;
        }

        private Status SendFrame(int length)
        {
            _unsent++;
            _sends++;
            var status = Begin(Kind.Send, _function.Out, length, _frame.AsSpan(0, length), 1);
            // A frame ends with a packet that is not full (ECM 1.2 §3.3.1).
            if (status != Status.Ok || length % _function.OutPacket != 0)
                return status;
            _sends++;
            return Begin(Kind.Send, _function.Out, 0, default, 0);
        }

        private Status SendBlock(NetSession session, int length)
        {
            _writer!.Add(_frame.AsSpan(0, length));
            while (_writer.HasRoom(MostFrame) && Take(session, out length))
                _writer.Add(_frame.AsSpan(0, length));
            var frames = _writer.Count;
            var block = _writer.Finish(_function.OutPacket);
            _unsent += frames;
            _sends++;
            return Begin(Kind.Send, _function.Out, block.Length, block, frames);
        }

        // A notice can be as long as a packet, and the transfer would then go on until the next. So smaller packets are asked for one by one.
        private Status AskForNotice()
        {
            if (_function.Notice == 0 || _noticeErrors == MostNoticeErrors)
                return Status.Ok;
            var bytes = _function.NoticePacket > UsualNoticeBytes ? _function.NoticePacket : _function.NoticePacket < NoticeHeadBytes ? NoticeHeadBytes : _function.NoticePacket;
            return Begin(Kind.Notice, _function.Notice, bytes, default, 0);
        }

        // One that goes wrong again and again is not asked any more: frames go through without it.
        private Status TakeNotice(UsbEnded ended)
        {
            if (ended.Result != Status.Ok)
            {
                if (_link.IsOver)
                    return Status.DeviceRemoved;
                _noticeErrors++;
                _noticeLength = 0;
                var status = _link.ClearHalt(_function.Notice);
                return status == Status.Ok ? AskForNotice() : status;
            }

            _noticeErrors = 0;
            if (_noticeLength + ended.Data.Length > MostNoticeBytes)
                _noticeLength = 0;
            if (ended.Data.Length <= MostNoticeBytes)
            {
                ended.Data.CopyTo(_notice.AsSpan(_noticeLength));
                _noticeLength += ended.Data.Length;
            }

            ReadNotice();
            return AskForNotice();
        }

        private void ReadNotice()
        {
            if (_noticeLength < NoticeHeadBytes)
                return;
            var length = NoticeHeadBytes + BlockLimits.Read16(_notice, 6);
            if (_notice[0] != FromClass || length > MostNoticeBytes)
            {
                _noticeLength = 0;
                return;
            }

            if (_noticeLength < length)
                return;
            _noticeLength = 0;
            if (_notice[1] == ConnectionNotice)
                _isUp = BlockLimits.Read16(_notice, 2) != 0;
            else if (_notice[1] == SpeedNotice && length >= NoticeHeadBytes + 4)
                _bitsPerSecond = BlockLimits.Read32(_notice, NoticeHeadBytes);
        }

        private readonly struct Pending
        {
            public Pending(Kind kind, int frames)
            {
                Kind = kind;
                Frames = frames;
            }

            public Kind Kind { get; }

            public int Frames { get; }
        }
    }
}
