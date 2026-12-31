#nullable enable
using System;
using DotOS.Abi;
using DotOS.Drivers.Usb;

namespace DotOS.Drivers.Block.UsbStorage
{
    /// <summary>
    /// One unit of a device (#84), such as a slot of a card reader: the SCSI commands, and what to do when one fails. Which medium is in it is
    /// counted in <see cref="Medium"/>, so that nothing meant for one reaches the next. Whoever uses it holds the controller's gate.
    /// </summary>
    internal sealed class ScsiUnit
    {
        private const int Attempts = 3;
        private const int RetryMilliseconds = 100;
        private const int SenseMilliseconds = 5_000;
        private const int LookMilliseconds = 5_000;

        private const byte TestUnitReady = 0x00;
        private const byte RequestSense = 0x03;
        private const byte Inquiry = 0x12;
        private const byte ModeSense6 = 0x1A;
        private const byte StartStopUnit = 0x1B;
        private const byte ReadCapacity10 = 0x25;
        private const byte Read10 = 0x28;
        private const byte Write10 = 0x2A;
        private const byte SynchronizeCache10 = 0x35;
        private const byte Read16 = 0x88;
        private const byte Write16 = 0x8A;
        private const byte ServiceIn16 = 0x9E;
        private const byte ReadCapacity16 = 0x10;

        private const int InquiryBytes = 36;
        private const int SenseBytes = 18;
        private const int ModeBytes = 192;
        private const byte AllPages = 0x3F;
        private const byte WriteProtected = 0x80;

        // Sense keys, and additional codes.
        private const int NoSense = 0;
        private const int RecoveredError = 1;
        private const int NotReady = 2;
        private const int HardwareError = 4;
        private const int IllegalRequest = 5;
        private const int UnitAttention = 6;
        private const int DataProtect = 7;
        private const int AbortedCommand = 0xB;
        private const byte IsBecomingReady = 0x04;
        private const byte NeedsStart = 0x02;
        private const byte MayHaveChanged = 0x28;
        private const byte NoMedium = 0x3A;

        private readonly BulkTransport _transport;
        private readonly UsbLink _link;
        private readonly int _milliseconds;
        private bool _hasNoFlush;
        private MediumMark? _mark;

        /// <param name="milliseconds">How long a request may take, with all that is tried.</param>
        public ScsiUnit(BulkTransport transport, UsbLink link, byte number, int milliseconds)
        {
            _transport = transport;
            _link = link;
            _milliseconds = milliseconds;
            Number = number;
        }

        public byte Number { get; }

        /// <summary>Changes whenever the medium went, or may have been changed.</summary>
        public int Medium { get; private set; }

        /// <summary>Its medium can be taken out, or so it says.</summary>
        public bool IsRemovable { get; private set; }

        /// <summary>The disk that its medium was found to be; null when there is none.</summary>
        public UsbDisk? Disk { get; set; }

        /// <summary>The <see cref="Medium"/> that was ejected, or that is no disk this drives, and is left alone; -1 when there is none.</summary>
        public int LeftAlone { get; set; } = -1;

        /// <summary>Whether it is a disk, and what it calls itself.</summary>
        public Status Identify(out bool isDisk, out string name)
        {
            isDisk = false;
            name = string.Empty;
            Span<byte> command = new byte[6];
            command[0] = Inquiry;
            command[4] = InquiryBytes;
            var said = new byte[InquiryBytes];
            var status = Ask(command, default, said, isWhole: false, null, out var moved);
            if (status != Status.Ok)
                return status;
            // A device type of 0 with a qualifier of 0: there is such a unit, and it is a disk.
            isDisk = moved >= 5 && said[0] == 0;
            IsRemovable = (said[1] & 0x80) != 0;
            name = Text(said, 8, 16) + " " + Text(said, 16, 32);
            return Status.Ok;
        }

        /// <summary>Waits for a medium to be ready. <see cref="Status.NotFound"/> when there is none.</summary>
        public Status WaitUntilReady()
        {
            Span<byte> command = new byte[6];
            command[0] = TestUnitReady;
            return Ask(command, default, default, isWhole: false, null, out _);
        }

        /// <summary>One look, without waiting; afterwards <see cref="Medium"/> says whether it is still the same.</summary>
        public bool IsReady()
        {
            Span<byte> command = new byte[6];
            command[0] = TestUnitReady;
            var status = _transport.Run(Number, command, default, default, LookMilliseconds, null, out _);
            if (status != Status.Ok)
                Judge(status, out _, out _);
            return status == Status.Ok;
        }

        public Status Measure(out ulong blocks, out uint blockBytes)
        {
            blocks = 0;
            blockBytes = 0;
            Span<byte> command = new byte[10];
            command[0] = ReadCapacity10;
            var said = new byte[32];
            var status = Ask(command, default, said.AsSpan(0, 8), isWhole: true, null, out _);
            if (status != Status.Ok)
                return status;
            ulong last = Numbers.ReadHigh(said, 0, 4);
            blockBytes = (uint)Numbers.ReadHigh(said, 4, 4);
            if (last == uint.MaxValue)
            {
                // More than that command can say.
                Span<byte> longer = new byte[16];
                longer[0] = ServiceIn16;
                longer[1] = ReadCapacity16;
                longer[13] = (byte)said.Length;
                status = Ask(longer, default, said, isWhole: false, null, out var moved);
                if (status == Status.Ok && moved < 12)
                    status = Status.DeviceError;
                if (status != Status.Ok)
                    return status;
                last = Numbers.ReadHigh(said, 0, 8);
                blockBytes = (uint)Numbers.ReadHigh(said, 8, 4);
            }

            blocks = last + 1;
            return blocks == 0 ? Status.DeviceError : Status.Ok;
        }

        /// <summary>One that does not say is taken to be writable: a write that it refuses fails.</summary>
        public bool IsWriteProtected()
        {
            Span<byte> command = new byte[6];
            command[0] = ModeSense6;
            command[2] = AllPages;
            command[4] = ModeBytes;
            var said = new byte[ModeBytes];
            return Ask(command, default, said, isWhole: false, null, out var moved) == Status.Ok && moved >= 4 && (said[2] & WriteProtected) != 0;
        }

        public Status Read(ulong block, uint count, Span<byte> into, Func<bool> isCancelled) => Transfer(Read10, Read16, block, count, default, into, isCancelled);

        public Status Write(ulong block, uint count, ReadOnlySpan<byte> data, Func<bool> isCancelled) => Transfer(Write10, Write16, block, count, data, default, isCancelled);

        /// <summary>Many sticks do not know the command. Then there is no more that can be asked of them.</summary>
        /// <param name="isUnknown">So it is, and nobody was told yet.</param>
        public Status Flush(Func<bool> isCancelled, out bool isUnknown)
        {
            isUnknown = false;
            if (_hasNoFlush)
                return Status.Ok;
            Span<byte> command = new byte[10];
            command[0] = SynchronizeCache10;
            var status = Ask(command, default, default, isWhole: false, isCancelled, out _);
            if (status != Status.NotImplemented)
                return status;
            isUnknown = _hasNoFlush = true;
            return Status.Ok;
        }

        /// <summary>Before the machine sleeps (#109), while nothing else is asked of it.</summary>
        public void Remember() => _mark = Disk is { IsGone: false } disk ? MediumMark.Of(this, disk.Blocks, disk.BlockBytes) : null;

        /// <summary>
        /// After it. A unit that lost its power says that its medium may have been changed, whether or not it was: only what is on it tells. One that
        /// cannot be told from another is taken to be another.
        /// </summary>
        public void Return()
        {
            var medium = Medium;
            var wasLeftAlone = LeftAlone == Medium;
            var status = Status.TimedOut;
            // It has several things to say first.
            for (var i = 0; i < Attempts && status != Status.Ok && status != Status.NotFound && !_link.IsOver; i++)
                status = WaitUntilReady();
            if (Disk != null)
                Medium = status == Status.Ok && _mark != null && _mark.IsOn(this) ? medium : medium + 1;
            else if (wasLeftAlone)
                LeftAlone = Medium;
            _mark = null;
        }

        /// <summary>For one that is left alone.</summary>
        public void StopMedium()
        {
            var status = StartStop(isStart: false);
            if (status != Status.Ok)
                Judge(status, out _, out _);
        }

        private Status Transfer(byte command10, byte command16, ulong block, uint count, ReadOnlySpan<byte> sent, Span<byte> into, Func<bool> isCancelled)
        {
            Span<byte> command = new byte[16];
            if (block + count <= uint.MaxValue)
            {
                command[0] = command10;
                Numbers.WriteHigh(command, 2, 4, block);
                Numbers.WriteHigh(command, 7, 2, count);
                command = command.Slice(0, 10);
            }
            else
            {
                command[0] = command16;
                Numbers.WriteHigh(command, 2, 8, block);
                Numbers.WriteHigh(command, 10, 4, count);
            }

            var status = Ask(command, sent, into, isWhole: true, isCancelled, out _);
            return status == Status.NotImplemented ? Status.DeviceError : status;
        }

        // Until it worked, or there is no point in trying again. NotFound without a medium, also when it was changed: the command was for another.
        private Status Ask(ReadOnlySpan<byte> command, ReadOnlySpan<byte> sent, Span<byte> into, bool isWhole, Func<bool>? isCancelled, out int moved)
        {
            var end = _link.Milliseconds + (ulong)_milliseconds;
            var medium = Medium;
            for (var attempts = 1; ; attempts++)
            {
                var now = _link.Milliseconds;
                var left = now < end ? (int)(end - now) : 1;
                var status = _transport.Run(Number, command, sent, into, left, isCancelled, out moved);
                if (status == Status.Ok && (!isWhole || moved == sent.Length + into.Length))
                    return Status.Ok;
                if (_link.IsOver || isCancelled?.Invoke() == true)
                    return Status.DeviceRemoved;
                var isWaiting = false;
                var isWorthIt = true;
                status = status == Status.Ok ? Status.DeviceError : Judge(status, out isWorthIt, out isWaiting);
                if (Medium != medium && isCancelled != null)
                    return Status.NotFound;
                attempts -= isWaiting ? 1 : 0;
                if (!isWorthIt || attempts == Attempts || _link.Milliseconds >= end)
                    return status;
                if (isWaiting && _link.Pause(RetryMilliseconds) != Status.Ok)
                    return Status.DeviceRemoved;
            }
        }

        /// <summary>
        /// Why the last command failed. Also after one whose end was lost: that may have said that the medium was changed, which is said once
        /// only, and the next command would be for the new one. Without an answer it is taken to have been changed.
        /// </summary>
        /// <param name="isWorthIt">It may work the next time.</param>
        /// <param name="isWaiting">It will, but takes a while.</param>
        private Status Judge(Status failure, out bool isWorthIt, out bool isWaiting)
        {
            isWaiting = false;
            isWorthIt = true;
            if (failure != Status.DeviceError && !IsRemovable)
                return failure;
            Span<byte> command = new byte[6];
            command[0] = RequestSense;
            command[4] = SenseBytes;
            Span<byte> said = new byte[SenseBytes];
            if (_transport.Run(Number, command, default, said, SenseMilliseconds, null, out var moved) != Status.Ok || moved < 8)
            {
                Suspect();
                return Status.TimedOut;
            }

            var code = moved > 12 ? said[12] : (byte)0;
            var qualifier = moved > 13 ? said[13] : (byte)0;
            switch (said[2] & 0xF)
            {
                case NoSense:
                    return failure;
                case NotReady when code == NoMedium:
                    Medium++;
                    isWorthIt = false;
                    return Status.NotFound;
                case NotReady:
                    isWaiting = true;
                    if (code == IsBecomingReady && qualifier == NeedsStart && LeftAlone != Medium && StartStop(isStart: true) != Status.Ok)
                        Suspect();
                    return Status.TimedOut;
                case UnitAttention:
                    // A fixed disk says so too when it wakes up.
                    if (code == MayHaveChanged)
                        Suspect();
                    return Status.DeviceError;
                case RecoveredError or HardwareError or AbortedCommand:
                    return Status.DeviceError;
                case IllegalRequest:
                    isWorthIt = false;
                    return Status.NotImplemented;
                case DataProtect:
                    isWorthIt = false;
                    return Status.MissingRights;
                default:
                    isWorthIt = false;
                    return Status.DeviceError;
            }
        }

        private void Suspect() => Medium += IsRemovable ? 1 : 0;

        private Status StartStop(bool isStart)
        {
            Span<byte> command = new byte[6];
            command[0] = StartStopUnit;
            command[4] = isStart ? (byte)1 : (byte)0;
            return _transport.Run(Number, command, default, default, _milliseconds, null, out _);
        }

        // It goes into the log, and is the device's word.
        private static string Text(byte[] from, int first, int end)
        {
            while (end > first && from[end - 1] is (byte)' ' or 0)
                end--;
            var text = new char[end - first];
            for (var i = 0; i < text.Length; i++)
                text[i] = from[first + i] is >= 0x20 and < 0x7F ? (char)from[first + i] : '?';
            return new string(text);
        }
    }
}
