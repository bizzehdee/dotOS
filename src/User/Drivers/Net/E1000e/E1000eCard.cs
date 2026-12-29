#nullable enable
using System;
using System.Threading;
using DotKernel.Abi;
using DotKernel.Drivers.Block;
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Net.E1000e
{
    /// <summary>
    /// An Intel 82574 (#87) with one ring each way. The card's memory is the driver's own: frames are copied. It does not offer to cut long
    /// segments: the card can then send wrong data with a right checksum, or stop (specification update, errata 17 and 23).
    /// </summary>
    internal sealed class E1000eCard : INetCard
    {
        private const int DescriptorBytes = 16;
        private const int ReceiveCount = 256;
        private const int SendCount = 128;
        private const int PieceBytes = 2048;
        private const int UsualMtu = 1500;
        private const int TagBytes = 4;
        private const int MostFrame = NetBatch.EthernetHeaderBytes + TagBytes + UsualMtu;
        private const int LeastFrame = 60;
        private const int DescriptorsForOne = 2;                // the checksum's place, and the frame
        private const int TcpChecksumOffset = 16;
        private const int UdpChecksumOffset = 6;
        private const uint Interrupts = Registers.CauseSent | Registers.CauseLink | Registers.CauseFewBuffers | Registers.CauseOverrun | Registers.CauseReceived;
        private const uint ThrottleUnits = 195;                 // at most 20,000 interrupts in a second
        private const uint Nothing = uint.MaxValue;             // what a card that is gone answers

        private const int QuietMilliseconds = 10;
        private const int ResetMilliseconds = 100;
        private const int PhySetUpMilliseconds = 25;
        private const int PhyMilliseconds = 100;
        private const uint PhyControl = 0;
        private const uint PhyPoweredDown = 1u << 11;
        private const uint PhyNegotiateAgain = 1u << 9;

        private readonly RegisterBlock _registers;
        private readonly Func<int, DmaBuffer?> _allocate;
        private readonly bool _hasInterrupt;
        private readonly Action<bool> _setBusMaster;
        private readonly byte[] _frame = new byte[MostFrame];
        private readonly int[] _descriptors = new int[SendCount];   // that the frame which starts there takes
        private DmaBuffer? _receiveRing;
        private DmaBuffer? _receiveData;
        private DmaBuffer? _sendRing;
        private DmaBuffer? _sendData;
        private int _receiveNext;
        private int _sendNext;
        private int _sendOldest;
        private int _sendUsed;
        private int _unsent;
        private int _checksumPlace;                             // what the card was last told of where checksums go
        private bool _isUp;

        private E1000eCard(RegisterBlock registers, Func<int, DmaBuffer?> allocate, bool hasInterrupt, Action<bool> setBusMaster)
        {
            _registers = registers;
            _allocate = allocate;
            _hasInterrupt = hasInterrupt;
            _setBusMaster = setBusMaster;
        }

        public ulong Address { get; private set; }

        public int Mtu => UsualMtu;

        public NetOffloads Offloads => NetOffloads.SendChecksum | NetOffloads.ReceiveChecksum;

        // Without a link the card keeps what it has: it has not stopped.
        public int Unsent => _isUp ? _unsent : 0;

        /// <summary>Brings the card up with DMA memory from <paramref name="allocate"/> (null when it has none).</summary>
        /// <param name="setBusMaster">Whether the card may use memory; it may not until this says so.</param>
        public static Status Open(RegisterBlock registers, Func<int, DmaBuffer?> allocate, bool hasInterrupt, Action<bool> setBusMaster, out E1000eCard? card)
        {
            card = null;
            if (registers.Length < Registers.LeastBytes)
                return Status.NotImplemented;
            var opened = new E1000eCard(registers, allocate, hasInterrupt, setBusMaster);
            var status = opened.Restart();
            if (status == Status.Ok)
                card = opened;
            else
                opened.Stop();
            return status;
        }

        public Status Restart()
        {
            _isUp = false;
            var status = Reset();
            if (status == Status.Ok)
                status = ReadAddress();
            if (status == Status.Ok)
                status = AllocateMemory();
            if (status != Status.Ok)
                return status;
            Adjust();
            WakePhy();
            SetUpSending();
            SetUpReceiving();
            _setBusMaster(true);
            _registers.Write32(Registers.SendControl, (_registers.Read32(Registers.SendControl) & ~Registers.SendCollisions)
                | Registers.SendUsualCollisions | Registers.SendAgainWhenLate | Registers.SendPad | Registers.SendEnable);
            _registers.Write32(Registers.ReceiveControl, Registers.ReceiveStripCrc | Registers.ReceiveBroadcast | Registers.ReceiveAllMulticast | Registers.ReceiveEnable);
            // Only an enabled ring takes buffers.
            _registers.Write32(Registers.ReceiveRing + Registers.RingTail, ReceiveCount - 1);
            var control = _registers.Read32(Registers.Control) & ~(Registers.ControlForceSpeed | Registers.ControlForceDuplex);
            _registers.Write32(Registers.Control, control | Registers.ControlLinkUp);
            return _registers.IsGone ? Status.DeviceRemoved : Status.Ok;
        }

        public NetProgress Move(NetSession session)
        {
            // The cause is only read while no interrupt is enabled: one that comes at that moment would be lost otherwise (erratum 12). What comes
            // after it interrupts once they are enabled again.
            _registers.Write32(Registers.MaskClear, uint.MaxValue);
            var cause = _registers.Read32(Registers.Cause);
            var state = _registers.Read32(Registers.State);
            if (_registers.IsGone || (cause == Nothing && state == Nothing))
                return NetProgress.Broken;
            _isUp = (state & Registers.StateLinkUp) != 0;
            session.SetLink(_isUp, SpeedOf(state));
            Send(session);
            var progress = Receive(session);
            if (progress == NetProgress.Idle && _hasInterrupt)
                _registers.Write32(Registers.MaskSet, Interrupts);
            return progress;
        }

        public void Stop()
        {
            Reset();
            _setBusMaster(false);
        }

        private static ulong SpeedOf(uint state) => (state >> Registers.StateSpeedShift & 3) switch
        {
            0 => 10_000_000,
            1 => 100_000_000,
            _ => 1_000_000_000,
        };

        private static void Pause(int milliseconds) => CompletionWait.PollStopping(() => false, milliseconds);

        // Receiving is not turned off by itself: that can leave the card's buffer broken (erratum 18). The reset ends it.
        private Status Reset()
        {
            _registers.Write32(Registers.MaskClear, uint.MaxValue);
            var control = _registers.Read32(Registers.Control);
            if (_registers.IsGone || control == Nothing)
                return Status.DeviceRemoved;
            _registers.Write32(Registers.Control, control | Registers.ControlMasterDisable);
            _registers.Write32(Registers.SendControl, _registers.Read32(Registers.SendControl) & ~Registers.SendEnable);
            // One that still uses memory after this is reset all the same.
            CompletionWait.PollStopping(() => (_registers.Read32(Registers.State) & Registers.StateMasterEnable) == 0, ResetMilliseconds);
            Pause(QuietMilliseconds);

            // The card's own firmware uses the PHY too. The reset gives it back.
            OwnPhy();
            _registers.Write32(Registers.Control, control | Registers.ControlMasterDisable | Registers.ControlReset);
            Pause(1);
            var isReset = CompletionWait.PollStopping(() => (_registers.Read32(Registers.Control) & Registers.ControlReset) == 0
                && (_registers.Read32(Registers.Eeprom) & Registers.EepromLoaded) != 0, ResetMilliseconds);
            if (_registers.IsGone || _registers.Read32(Registers.Control) == Nothing)
                return Status.DeviceRemoved;
            if (!isReset)
                return Status.TimedOut;
            DisownPhy();
            Pause(PhySetUpMilliseconds);
            _registers.Write32(Registers.MaskClear, uint.MaxValue);
            _registers.Read32(Registers.Cause);
            return Status.Ok;
        }

        // The reset loaded it from the card's own store.
        private Status ReadAddress()
        {
            var high = _registers.Read32(Registers.AddressHigh);
            var address = _registers.Read32(Registers.AddressLow) | (ulong)(high & 0xFFFF) << 32;
            if ((high & Registers.AddressValid) == 0 || address == 0 || (address & 1) != 0)
                return Status.InvalidArgument;
            // One that comes back with another is not the card that the client knows.
            if (Address != 0 && Address != address)
                return Status.DeviceRemoved;
            Address = address;
            return Status.Ok;
        }

        // It stays when the card is started again: that was reset, and holds none of it.
        private Status AllocateMemory()
        {
            _receiveRing ??= _allocate(ReceiveCount * DescriptorBytes);
            _receiveData ??= _allocate(ReceiveCount * PieceBytes);
            _sendRing ??= _allocate(SendCount * DescriptorBytes);
            _sendData ??= _allocate(SendCount * PieceBytes);
            return _receiveRing == null || _receiveData == null || _sendRing == null || _sendData == null ? Status.QuotaExceeded : Status.Ok;
        }

        // What an 82574 needs set differently from how it comes out of a reset.
        private void Adjust()
        {
            Change(Registers.Control, 0, Registers.ControlReserved29);
            Change(Registers.ExtendedControl, Registers.ExtendedReserved22 | Registers.ExtendedDriverLoaded, Registers.ExtendedReserved23);
            Change(Registers.SendArbitration, Registers.SendArbitrationReserved26, Registers.SendArbitrationReserved);
            Change(Registers.ExpressControl, Registers.ExpressReserved22, 0);
            Change(Registers.ExpressControl2, Registers.ExpressCompletions, 0);
        }

        private void Change(ulong register, uint set, uint clear) => _registers.Write32(register, (_registers.Read32(register) & ~clear) | set);

        // Whoever had the card before may have turned the PHY off. One that does not answer is left: there is no link then.
        private void WakePhy()
        {
            if (OwnPhy() && AskPhy(Registers.PhyRead | PhyControl << Registers.PhyRegisterShift, out var control) && (control & PhyPoweredDown) != 0)
                AskPhy(Registers.PhyWrite | PhyControl << Registers.PhyRegisterShift | (control & ~PhyPoweredDown) | PhyNegotiateAgain, out _);
            DisownPhy();
        }

        private bool OwnPhy() => CompletionWait.PollStopping(() =>
        {
            Change(Registers.Ownership, Registers.OwnershipOfPhy, 0);
            return (_registers.Read32(Registers.Ownership) & Registers.OwnershipOfPhy) != 0;
        }, PhyMilliseconds);

        private void DisownPhy() => Change(Registers.Ownership, 0, Registers.OwnershipOfPhy);

        private bool AskPhy(uint question, out uint value)
        {
            _registers.Write32(Registers.Phy, question | Registers.PhyFirst);
            uint answer = 0;
            var isReady = CompletionWait.PollStopping(() => ((answer = _registers.Read32(Registers.Phy)) & Registers.PhyReady) != 0, PhyMilliseconds);
            value = answer & 0xFFFF;
            return isReady && (answer & Registers.PhyError) == 0;
        }

        private void SetUpSending()
        {
            _sendRing!.Span.Clear();
            _sendRing.SyncForDevice();
            _sendNext = _sendOldest = _sendUsed = _unsent = 0;
            _checksumPlace = -1;
            SetUpRing(Registers.SendRing, _sendRing, SendCount);
            var control = (_registers.Read32(Registers.SendRing + Registers.RingControl) & ~Registers.RingControlThresholds)
                | Registers.RingControlEach | Registers.RingControlReserved22;
            _registers.Write32(Registers.SendRing + Registers.RingControl, control);
            _registers.Write32(Registers.SecondSendRing + Registers.RingControl, control);
        }

        private void SetUpReceiving()
        {
            _receiveNext = 0;
            for (var i = 0; i < ReceiveCount; i++)
                GiveBuffer(i);
            SetUpRing(Registers.ReceiveRing, _receiveRing!, ReceiveCount);
            _registers.Write32(Registers.ReceiveRing + Registers.RingControl, Registers.RingControlEach);
            _registers.Write32(Registers.ReceiveFilter, _registers.Read32(Registers.ReceiveFilter) | Registers.ReceiveFilterExtended);
            _registers.Write32(Registers.ReceiveChecksum, Registers.ReceiveChecksumAll);
            _registers.Write32(Registers.Throttle, ThrottleUnits);
        }

        private void SetUpRing(ulong ring, DmaBuffer memory, int count)
        {
            _registers.Write32(ring + Registers.RingLow, (uint)memory.PhysicalAddress);
            _registers.Write32(ring + Registers.RingHigh, (uint)(memory.PhysicalAddress >> 32));
            _registers.Write32(ring + Registers.RingBytes, (uint)(count * DescriptorBytes));
            _registers.Write32(ring + Registers.RingHead, 0);
            _registers.Write32(ring + Registers.RingTail, 0);
        }

        private void Send(NetSession session)
        {
            while (_unsent != 0)
            {
                var last = (_sendOldest + _descriptors[_sendOldest] - 1) % SendCount;
                _sendRing!.SyncForCpu(last * DescriptorBytes, DescriptorBytes);
                if ((_sendRing.Read32((last * DescriptorBytes) + 12) & Registers.SendDone) == 0)
                    break;
                _sendUsed -= _descriptors[_sendOldest];
                _sendOldest = (last + 1) % SendCount;
                _unsent--;
            }

            var isAny = false;
            // One descriptor stays free: a ring whose ends meet is empty.
            while (_sendUsed + DescriptorsForOne < SendCount && session.TryTake(_frame, out var frame))
            {
                // Without a link nobody would get it, and the client would wait for its memory.
                if (!_isUp)
                    continue;
                Put(frame);
                isAny = true;
            }

            if (!isAny)
                return;
            Interlocked.MemoryBarrier();            // the descriptors before the tail
            _registers.Write32(Registers.SendRing + Registers.RingTail, (uint)_sendNext);
        }

        private void Put(NetFrame frame)
        {
            var first = _sendNext;
            var count = 1;
            var options = 0u;
            if ((frame.Flags & NetFrameFlags.NeedsChecksum) != 0)
            {
                var place = frame.ChecksumStart + frame.ChecksumOffset;
                // Some take what fills a short frame up for a part of the segment (#182).
                if (place > byte.MaxValue || frame.Length < LeastFrame)
                {
                    FillInChecksum(frame);
                }
                else
                {
                    options = Registers.SendInsertChecksum;
                    if (TellChecksumPlace(frame.ChecksumStart | place << 8, frame.ChecksumOffset == TcpChecksumOffset))
                        count++;
                }
            }

            var start = _sendNext * PieceBytes;
            var into = _sendData!.Span.Slice(start, PieceBytes);
            _frame.AsSpan(0, frame.Length).CopyTo(into);
            // Filled up here, so that nothing of an earlier frame goes with it.
            var length = frame.Length < LeastFrame ? LeastFrame : frame.Length;
            into.Slice(frame.Length, length - frame.Length).Clear();
            _sendData.SyncForDevice(start, length);
            PutDescriptor(_sendData.PhysicalAddress + (ulong)start, Registers.SendFrame | (uint)length, options);
            _descriptors[first] = count;
            _unsent++;
        }

        // It stays told until it is told another.
        private bool TellChecksumPlace(int place, bool isTcp)
        {
            var isKnown = _checksumPlace == place;
            _checksumPlace = place;
            if (!isKnown)
                PutDescriptor((ulong)place << 32, Registers.SendContext | (isTcp ? Registers.SendContextTcp : 0), 0);
            return !isKnown;
        }

        private void PutDescriptor(ulong address, uint command, uint options)
        {
            var at = _sendNext * DescriptorBytes;
            _sendRing!.Write64(at, address);
            _sendRing.Write32(at + 8, command);
            _sendRing.Write32(at + 12, options);
            _sendRing.SyncForDevice(at, DescriptorBytes);
            _sendNext = (_sendNext + 1) % SendCount;
            _sendUsed++;
        }

        // For what the card does not do right: it knows only places in the first 256 bytes. The field holds the sum of what is not in the frame (RFC 1071).
        private void FillInChecksum(NetFrame frame)
        {
            uint sum = 0;
            for (var i = frame.ChecksumStart; i < frame.Length; i++)
                sum += (i - frame.ChecksumStart) % 2 == 0 ? (uint)_frame[i] << 8 : _frame[i];
            while (sum >> 16 != 0)
                sum = (sum & 0xFFFF) + (sum >> 16);
            sum = ~sum & 0xFFFF;
            // In UDP 0 says that there is none.
            if (sum == 0 && frame.ChecksumOffset == UdpChecksumOffset)
                sum = 0xFFFF;
            _frame[frame.ChecksumStart + frame.ChecksumOffset] = (byte)(sum >> 8);
            _frame[frame.ChecksumStart + frame.ChecksumOffset + 1] = (byte)sum;
        }

        // At most a ring's worth, so that there is time to send as well.
        private NetProgress Receive(NetSession session)
        {
            var count = 0;
            var isBroken = false;
            while (count < ReceiveCount && !isBroken)
            {
                var at = _receiveNext * DescriptorBytes;
                _receiveRing!.SyncForCpu(at, DescriptorBytes);
                var state = _receiveRing.Read32(at + 8);
                if ((state & Registers.ReceivedDone) == 0)
                    break;
                Interlocked.MemoryBarrier();        // that it is done before what it says
                var length = (int)(_receiveRing.Read32(at + 12) & 0xFFFF);
                // Longer ones than a buffer were not asked for.
                isBroken = length > PieceBytes || (state & Registers.ReceivedWhole) == 0;
                if (!isBroken && length >= NetBatch.EthernetHeaderBytes && (state & Registers.ReceivedDamaged) == 0)
                {
                    var start = _receiveNext * PieceBytes;
                    _receiveData!.SyncForCpu(start, length);
                    // One whose checksum looks wrong is for the stack to judge: the card errs with long headers (erratum 21).
                    var isGood = (state & Registers.ReceivedChecked) != 0 && (state & (Registers.ReceivedUnchecked | Registers.ReceivedBadChecksum)) == 0;
                    session.Received(_receiveData.Span.Slice(start, length), isGood ? NetFrameFlags.ChecksumIsGood : NetFrameFlags.None);
                }

                GiveBuffer(_receiveNext);
                _receiveNext = (_receiveNext + 1) % ReceiveCount;
                count++;
            }

            if (count != 0)
            {
                Interlocked.MemoryBarrier();        // the descriptors before the tail
                _registers.Write32(Registers.ReceiveRing + Registers.RingTail, (uint)((_receiveNext + ReceiveCount - 1) % ReceiveCount));
                session.EndReceiving();
            }

            return isBroken ? NetProgress.Broken : count == ReceiveCount ? NetProgress.More : NetProgress.Idle;
        }

        private void GiveBuffer(int index)
        {
            var at = index * DescriptorBytes;
            _receiveData!.SyncForDevice(index * PieceBytes, PieceBytes);
            _receiveRing!.Write64(at, _receiveData.PhysicalAddress + (ulong)(index * PieceBytes));
            _receiveRing.Write64(at + 8, 0);
            _receiveRing.SyncForDevice(at, DescriptorBytes);
        }
    }
}
