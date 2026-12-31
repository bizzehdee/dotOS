#nullable enable
using System;
using System.Threading;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Block.Ahci
{
    /// <summary>
    /// One port of an AHCI controller, for the ATA disk on it (#70; ICH9 datasheet §14.4.3): one command at a time, in slot 0. After
    /// a failed command the port is stopped, reset if it has to be, and started again. Once the link changed, or another disk answers
    /// after a reset, <see cref="HasChanged"/> stays true and no request reaches the port until <see cref="Open"/> finds a disk anew (#72).
    /// </summary>
    internal sealed class AhciPort
    {
        public const ulong FirstPortAt = 0x100;
        public const ulong PortBytes = 0x80;

        // Registers, from the port's first.
        private const ulong CommandListAt = 0x00;
        private const ulong ReceivedAt = 0x08;
        private const ulong EventsAt = 0x10;
        private const ulong EventsEnabledAt = 0x14;
        private const ulong CommandAt = 0x18;
        private const ulong TaskFileAt = 0x20;
        private const ulong SignatureAt = 0x24;
        private const ulong LinkStatusAt = 0x28;
        private const ulong LinkControlAt = 0x2C;
        private const ulong LinkErrorsAt = 0x30;
        private const ulong IssuedAt = 0x38;

        private const uint Started = 1 << 0;
        private const uint SpinUp = 1 << 1;
        private const uint PowerOn = 1 << 2;
        private const uint ReceiveEnabled = 1 << 4;
        private const uint ReceiveRunning = 1 << 14;
        private const uint ListRunning = 1 << 15;
        private const uint IsHotPlugPort = 1 << 18;
        private const uint IsExternalPort = 1 << 21;

        private const uint EventDone = 1 << 0 | 1 << 1 | 1 << 3;                // a register, PIO setup or set-device-bits FIS
        private const uint EventUnplugged = 1 << 22 | 1 << 6;                   // PhyRdy changed, connection changed
        private const uint EventFailed = 1u << 30 | 1 << 29 | 1 << 28 | 1 << 27 | 1 << 24;  // task file, host bus, interface, overflow

        private const uint LinkDetection = 0xF;
        private const uint LinkUp = 3;
        private const uint LinkReset = 1;
        private const uint LinkNoSleep = 3 << 8;        // no partial or slumber state
        private const uint TaskBusy = 1 << 7 | 1 << 3;  // busy, or waiting to move data
        private const uint TaskError = 1 << 0;
        private const uint AtaSignature = 0x0000_0101;

        // Slot 0's header, what the controller receives, and the command table, in one page.
        private const int ReceivedOffset = 1024;
        private const int TableOffset = 2048;
        private const int RegionOffset = TableOffset + 0x80;
        private const int ControlBytes = 4096;
        private const int FisWords = 5;
        private const uint HeaderWrite = 1 << 6;
        private const uint OneRegion = 1 << 16;

        private const byte IdentifyCommand = 0xEC;
        private const byte ReadCommand = 0x25;
        private const byte WriteCommand = 0x35;
        private const byte FlushCommand = 0xEA;
        private const byte StandbyCommand = 0xE0;
        private const byte UseLba = 0x40;
        private const int IdentifyBytes = 512;
        private const ulong MostSectors = 1UL << 48;

        private const int DataBytes = 64 * 1024;
        private const int StopMilliseconds = 500;       // what the specification allows either engine
        private const int LinkMilliseconds = 1_000;
        private const int SpinUpMilliseconds = 30_000;

        // With the engines' stop less than Device waits for a driver.
        private const int StandbyMilliseconds = 5_000;

        private readonly RegisterBlock _registers;
        private readonly ulong _base;
        private readonly DmaBuffer _control;
        private readonly CompletionWait _wait;
        private readonly Func<bool> _isOver;
        private Lock _eventLock = new Lock();
        private uint _events;
        private DmaBuffer? _data;
        private AhciDisk? _disk;
        private bool _isDead;
        private bool _wasChanged;                       // before the machine slept
        private bool _isResetting;                      // under _eventLock: the link's changes are this driver's own

        public AhciPort(int number, RegisterBlock registers, DmaBuffer control, CompletionWait wait)
        {
            Number = number;
            _registers = registers;
            _base = FirstPortAt + (ulong)number * PortBytes;
            _control = control;
            _wait = wait;
            _isOver = () => TakeEvents(EventFailed | EventUnplugged) != 0 || (Get(IssuedAt) & 1) == 0 || IsCancelled;
        }

        public static int ControlMemoryBytes => ControlBytes;

        public static int DataMemoryBytes => DataBytes;

        public int Number { get; }

        public DmaBuffer Data => _data!;

        public Gate Gate { get; } = new Gate();

        /// <summary>Whether a device answers on the port's link.</summary>
        public bool IsLinkUp => (Get(LinkStatusAt) & LinkDetection) == LinkUp;

        /// <summary>Whether the platform lets a disk be taken off this port, as it says itself.</summary>
        public bool IsForHotPlug => (Get(CommandAt) & (IsHotPlugPort | IsExternalPort)) != 0;

        /// <summary>Whether the link went down or came up, other than by a reset, since a disk was last looked for.</summary>
        public bool HasChanged
        {
            get
            {
                TakeEvents(0);
                _eventLock.Enter();
                var hasChanged = !_isResetting && (_events & EventUnplugged) != 0;
                _eventLock.Exit();
                return hasChanged;
            }
        }

        private bool IsCancelled => _disk is { IsCancelled: true };

        /// <summary>
        /// Notes and clears the port's events, so that the controller can interrupt again; from its interrupt's thread and from the
        /// request's.
        /// </summary>
        public void CollectEvents() => TakeEvents(0);

        /// <summary>Stops the port and resets its link, without waiting for a device to answer: the first half of bringing it up.</summary>
        public void BeginReset()
        {
            _eventLock.Enter();
            _isResetting = true;
            _eventLock.Exit();
            _isDead = !StopEngines();
            if (_isDead)
                return;
            _control.Span.Clear();
            _control.SyncForDevice();
            WriteAddress(CommandListAt, _control.PhysicalAddress);
            WriteAddress(ReceivedAt, _control.PhysicalAddress + ReceivedOffset);
            Set(CommandAt, Get(CommandAt) | ReceiveEnabled | SpinUp | PowerOn);
            ResetLink();
        }

        /// <summary>
        /// The second half, for a port whose link is up: waits for the disk to be ready and asks what it is, with the memory for its
        /// data. <see cref="Status.NotImplemented"/> for what is no ATA disk, or one without 48-bit addresses. Nothing may use the disk
        /// that was here before.
        /// </summary>
        public Status Open(DmaBuffer data, out AhciDisk? disk)
        {
            disk = null;
            _disk = null;
            _data = data;
            byte[]? identity = null;
            var status = Begin();
            if (status == Status.Ok)
                status = Identify(out identity);
            if (status == Status.Ok)
                status = ReadGeometry(identity!, out disk);
            if (status != Status.Ok)
            {
                StopList();
                Set(EventsEnabledAt, EventUnplugged);
            }

            _disk = disk;
            return status;
        }

        /// <summary>For a port on which nothing answered: the second half too, and from then on it says when something is plugged in.</summary>
        public void LeaveEmpty()
        {
            ClearErrors();
            Set(EventsEnabledAt, EventUnplugged);
        }

        /// <summary>
        /// Puts the disk, which nothing uses any more, in standby and stops the port (#72). The link stays up: it is what says that the
        /// disk was taken out.
        /// </summary>
        public void Rest()
        {
            Gate.Enter();
            _disk = null;
            if (!_isDead && !HasChanged && Issue(StandbyCommand, 0, 0, 0, false, StandbyMilliseconds) != Status.Ok)
                Debug.Print("the disk on port " + Number + " did not confirm that it is in standby");
            Set(EventsEnabledAt, EventUnplugged);
            _isDead |= !StopList();
            Gate.Exit();
        }

        /// <summary>Before the machine sleeps (#109): the request under way ends, and others wait for <see cref="Resume"/>.</summary>
        public void Suspend()
        {
            Gate.Enter();
            // The link's changes are the machine's own from here on.
            _eventLock.Enter();
            _wasChanged = (_events & EventUnplugged) != 0;
            _isResetting = true;
            _eventLock.Exit();
            StopEngines();
        }

        /// <summary>After it, once <see cref="BeginReset"/> was called and the links had their time.</summary>
        public void Resume()
        {
            var disk = _disk;
            if (disk != null && !_isDead)
                Return(disk);
            else
                LeaveEmpty();
            if (_wasChanged)
                NoteChange();
            Gate.Exit();
        }

        public Status Read(AhciDisk disk, ulong block, uint count) => Transfer(disk, ReadCommand, block, count);

        public Status Write(AhciDisk disk, ulong block, uint count) => Transfer(disk, WriteCommand, block, count);

        public Status Flush(AhciDisk disk) => Run(disk, FlushCommand, 0, 0, 0, false, DiskLimits.FlushMilliseconds);

        /// <summary>For a controller that is still there: the port uses none of the driver's memory after this; false when it would not stop.</summary>
        public bool Stop()
        {
            Set(EventsEnabledAt, 0);
            return StopEngines();
        }

        private Status Transfer(AhciDisk disk, byte command, ulong block, uint count)
        {
            var bytes = (int)(count * disk.BlockBytes);
            var isWrite = command == WriteCommand;
            if (isWrite)
                Data.SyncForDevice(0, bytes);
            var status = Run(disk, command, block, count, bytes, isWrite, DiskLimits.RequestMilliseconds);
            if (status != Status.Ok || isWrite)
                return status;
            // What it did not write is from an earlier request.
            _control.SyncForCpu(0, 32);
            if (_control.Read32(4) != (uint)bytes)
                return Status.DeviceError;
            Data.SyncForCpu(0, bytes);
            return Status.Ok;
        }

        private Status Run(AhciDisk disk, byte command, ulong block, uint count, int bytes, bool isWrite, int milliseconds)
        {
            if (_disk != disk)
                return Status.DeviceRemoved;
            if (_isDead)
                return HasChanged ? Status.DeviceRemoved : Status.DeviceError;
            var status = Issue(command, block, count, bytes, isWrite, milliseconds);
            if (status is Status.Ok or Status.DeviceRemoved)
                return status;
            if (HasChanged)
                return Status.DeviceRemoved;
            Recover(disk);
            return status;
        }

        // One command and its end; the port is as the command left it.
        private Status Issue(byte command, ulong block, uint count, int bytes, bool isWrite, int milliseconds)
        {
            TakeEvents(EventFailed);
            _control.Write32(0, FisWords | (isWrite ? HeaderWrite : 0) | (bytes != 0 ? OneRegion : 0));
            _control.Write32(4, 0);
            _control.Write64(8, _control.PhysicalAddress + TableOffset);
            // A register FIS from the host that carries a command.
            _control.Write32(TableOffset, 0x27 | 0x80 << 8 | (uint)command << 16);
            _control.Write32(TableOffset + 4, (uint)block & 0xFF_FFFF | (uint)UseLba << 24);
            _control.Write32(TableOffset + 8, (uint)(block >> 24) & 0xFF_FFFF);
            _control.Write32(TableOffset + 12, count & 0xFFFF);
            _control.Write32(TableOffset + 16, 0);
            if (bytes != 0)
            {
                _control.Write64(RegionOffset, _data!.PhysicalAddress);
                _control.Write32(RegionOffset + 8, 0);
                _control.Write32(RegionOffset + 12, (uint)bytes - 1);
            }

            _control.SyncForDevice();
            Interlocked.MemoryBarrier();            // the command before it is issued
            // As late as can be: a disk that takes this one's place from here on would get the command.
            if (HasChanged)
                return Status.DeviceRemoved;
            Set(IssuedAt, 1);
            var status = _wait.Until(_isOver, milliseconds);
            if (status != Status.Ok)
                return status;
            if (IsCancelled)
                return Status.DeviceRemoved;
            return (Get(IssuedAt) & 1) != 0 || TakeEvents(EventFailed) != 0 || (Get(TaskFileAt) & TaskError) != 0 ? Status.DeviceError : Status.Ok;
        }

        // Stop, clear what went wrong, reset the link if the disk is stuck, start.
        private void Recover(AhciDisk disk)
        {
            var isStuck = !StopList();
            if (isStuck || (Get(TaskFileAt) & TaskBusy) != 0)
            {
                Debug.Print("port " + Number + " is stuck; resetting it");
                BeginReset();
                if (_isDead)
                    return;
                Return(disk);
                return;
            }

            ClearErrors();
            Set(CommandAt, Get(CommandAt) | Started);
        }

        // After the link was reset: goes on with the disk if it is still that one.
        private void Return(AhciDisk disk)
        {
            var isLinkUp = _wait.Poll(() => IsLinkUp || IsCancelled, LinkMilliseconds) && IsLinkUp;
            byte[]? identity = null;
            var isBack = Begin() == Status.Ok && Identify(out identity) == Status.Ok;
            _isDead = !isBack;
            // It went during the reset, whose own changes of the link hide that.
            if (!isLinkUp || (isBack && !IsSameDisk(identity!, disk.Identity)))
                NoteChange();
        }

        // Waits until the disk behind an established link has said what it is, and starts the port.
        private Status Begin()
        {
            if (_isDead)
            {
                ClearErrors();
                return Status.DeviceError;
            }

            var isReady = IsLinkUp && _wait.Poll(() => (Get(TaskFileAt) & (TaskBusy | TaskError)) == 0 || !IsLinkUp || IsCancelled, SpinUpMilliseconds)
                && IsLinkUp && !IsCancelled;
            // Before it says what it is, so that a change from here on is known to be one.
            ClearErrors();
            if (!isReady)
                return _wait.IsCancelled || IsCancelled || !IsLinkUp ? Status.DeviceRemoved : Status.TimedOut;
            if (Get(SignatureAt) != AtaSignature)
                return Status.NotImplemented;
            Set(EventsEnabledAt, EventDone | EventFailed | EventUnplugged);
            Set(CommandAt, Get(CommandAt) | Started);
            return Status.Ok;
        }

        private Status Identify(out byte[]? identity)
        {
            identity = null;
            _data!.Span.Slice(0, IdentifyBytes).Clear();
            _data.SyncForDevice(0, IdentifyBytes);
            var status = Issue(IdentifyCommand, 0, 0, IdentifyBytes, false, SpinUpMilliseconds);
            if (status != Status.Ok)
                return status;
            _data.SyncForCpu(0, IdentifyBytes);
            identity = _data.Span.Slice(0, IdentifyBytes).ToArray();
            return Status.Ok;
        }

        private Status ReadGeometry(byte[] identity, out AhciDisk? disk)
        {
            disk = null;
            const int commandSets = 83;
            const int sectors = 100;
            const int sectorSize = 106;
            const int sectorWords = 117;
            // Bits 15:14 are 01 in a word that says anything.
            var isValid = (Word(identity, commandSets) & 0xC000) == 0x4000;
            var hasLongAddresses = (Word(identity, commandSets) & 1 << 10) != 0;
            if (!isValid || !hasLongAddresses)
                return Status.NotImplemented;
            ulong count = 0;
            for (var i = 3; i >= 0; i--)
                count = count << 16 | Word(identity, sectors + i);
            var bytes = DiskLimits.LeastBlockBytes;
            if ((Word(identity, sectorSize) & 0xD000) == 0x5000)
            {
                var words = Word(identity, sectorWords) | Word(identity, sectorWords + 1) << 16;
                bytes = words > DiskLimits.MostBlockBytes ? 0 : words * 2;
            }

            if (count == 0 || count > MostSectors || !DiskLimits.IsBlockSize(bytes))
                return Status.NotImplemented;
            disk = new AhciDisk(this, identity, count, bytes);
            return Status.Ok;
        }

        // Its serial number, model and size.
        private static bool IsSameDisk(byte[] identity, byte[] known)
        {
            for (var word = 0; word < IdentifyBytes / 2; word++)
            {
                var matters = word is (>= 10 and < 20) or (>= 27 and < 47) or (>= 100 and < 104) or 106 or 117 or 118;
                if (matters && Word(identity, word) != Word(known, word))
                    return false;
            }

            return true;
        }

        private static uint Word(byte[] identity, int word) => identity[word * 2] | (uint)identity[word * 2 + 1] << 8;

        private void NoteChange()
        {
            _eventLock.Enter();
            _events |= EventUnplugged;
            _eventLock.Exit();
        }

        // Moves what the port reported to _events, and gives and forgets those of `wanted`; the unplugged ones are kept.
        private uint TakeEvents(uint wanted)
        {
            _eventLock.Enter();
            var now = Get(EventsAt);
            if (now != 0 && now != uint.MaxValue)       // all ones: the controller is gone
            {
                // PhyRdy's event is cleared through the link's error register, before its own.
                if ((now & EventUnplugged) != 0)
                    Set(LinkErrorsAt, Get(LinkErrorsAt));
                Set(EventsAt, now);
                _events |= now;
            }

            var taken = _events & wanted;
            _events &= ~(wanted & ~EventUnplugged);
            _eventLock.Exit();
            return taken;
        }

        // Also the end of a reset.
        private void ClearErrors()
        {
            _eventLock.Enter();
            _isResetting = false;
            Set(LinkErrorsAt, uint.MaxValue);
            Set(EventsAt, uint.MaxValue);
            _events = 0;
            _eventLock.Exit();
        }

        private bool StopList()
        {
            Set(CommandAt, Get(CommandAt) & ~Started);
            return CompletionWait.PollStopping(() => (Get(CommandAt) & ListRunning) == 0, StopMilliseconds);
        }

        private bool StopEngines()
        {
            var isStopped = StopList();
            Set(CommandAt, Get(CommandAt) & ~ReceiveEnabled);
            return CompletionWait.PollStopping(() => (Get(CommandAt) & ReceiveRunning) == 0, StopMilliseconds) && isStopped;
        }

        // Only while the port is stopped (PxSCTL.DET); the reset lasts at least a millisecond.
        private void ResetLink()
        {
            Set(LinkControlAt, LinkNoSleep | LinkReset);
            Thread.Sleep(2);
            Set(LinkControlAt, LinkNoSleep);
        }

        private uint Get(ulong at) => _registers.Read32(_base + at);

        private void Set(ulong at, uint value) => _registers.Write32(_base + at, value);

        private void WriteAddress(ulong at, ulong address)
        {
            Set(at, (uint)address);
            Set(at + 4, (uint)(address >> 32));
        }
    }
}
