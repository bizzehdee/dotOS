#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Drivers.Usb
{
    /// <summary>
    /// A class driver's side of its <see cref="IUsbInterface"/> (#82), for one thread: requests are waited for, and transfers that were begun
    /// go on beside them. Once the device is gone, or <see cref="Cancel"/> was called, everything is <see cref="Status.DeviceRemoved"/>.
    /// </summary>
    internal sealed class UsbLink
    {
        public const int RequestMilliseconds = 5_000;

        private const int LeastArray = 64;
        private const ulong EndedBit = 1;
        private const ulong CancelBit = 2;
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private readonly IUsbInterface _usb;
        private readonly Func<ulong> _milliseconds;
        private readonly Notification _changed;
        private readonly Queue<UsbEnded> _ended = new Queue<UsbEnded>();
        private ulong _awaited;                                 // the one that is waited for, or 0
        private bool _hasEnded;                                 // then this is how
        private Status _result;
        private int _moved;
        private PageBuffer? _pages;
        private volatile bool _isOver;
        private volatile bool _isAsleep;
        private volatile bool _isResting;

        private UsbLink(IUsbInterface usb, Func<ulong> milliseconds, Notification changed)
        {
            _usb = usb;
            _milliseconds = milliseconds;
            _changed = changed;
        }

        public UsbSpeed Speed { get; private set; }

        /// <summary>How many hubs there are on the way to it.</summary>
        public uint Depth { get; private set; }

        /// <summary>The interface's own, and those that belong to it: the device's word.</summary>
        public byte[] Descriptors { get; private set; } = new byte[0];

        public bool IsOver => _isOver;

        public ulong Milliseconds => _milliseconds();

        /// <param name="milliseconds">A clock that only goes forward.</param>
        public static Status Open(IUsbInterface usb, Func<ulong> milliseconds, out UsbLink? link)
        {
            link = null;
            var changed = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            var opened = new UsbLink(usb, milliseconds, changed);
            status = opened.Begin();
            if (status == Status.Ok)
                link = opened;
            else
                opened.Close();
            return status;
        }

        /// <summary>From any thread: whoever waits stops.</summary>
        public void Cancel()
        {
            _isOver = true;
            _changed.Signal(CancelBit);
        }

        /// <summary>From any thread: whoever waits in <see cref="Move"/> looks whether it still should.</summary>
        public void Nudge() => _changed.Signal(CancelBit);

        /// <summary>From any thread: the machine is about to sleep (#109). <see cref="IsResting"/> says when whoever uses this has stopped.</summary>
        public void Suspend()
        {
            _isAsleep = true;
            Nudge();
        }

        /// <summary>From any thread: it woke up.</summary>
        public void Resume()
        {
            _isAsleep = false;
            Nudge();
        }

        /// <summary>Nobody asks anything of the device, until <see cref="Resume"/>.</summary>
        public bool IsResting => _isResting || _isOver;

        /// <summary>Nobody uses it any more.</summary>
        public void Leave() => _isResting = true;

        /// <summary>
        /// Between two things to do: when the machine is about to sleep, this returns after it has woken up, and is true. The bus finds the device again by
        /// itself and keeps what is under way, but the device has forgotten what it was told.
        /// </summary>
        public bool Rest()
        {
            if (!_isAsleep)
                return false;
            _isResting = true;
            while (_isAsleep && !_isOver)
                _changed.Wait(RequestMilliseconds * NanosecondsPerMillisecond, out _);
            _isResting = false;
            return true;
        }

        /// <summary>Once no thread uses it.</summary>
        public void Close() => _changed.Close();

        /// <summary>A control request (USB 2.0 §9.3) without data, or with <paramref name="sent"/>.</summary>
        public Status Send(byte type, byte request, uint value, uint index, byte[]? sent = null) => Request(type, request, value, index, sent ?? new byte[0], sent?.Length ?? 0, out _);

        /// <summary>One that has the device send up to <paramref name="bytes"/>; it can be less.</summary>
        public Status Read(byte type, byte request, uint value, uint index, int bytes, out byte[] said) => Request(type, request, value, index, new byte[0], bytes, out said);

        /// <summary>Asks an endpoint for up to so many bytes, or sends it <paramref name="sent"/>. <see cref="TryTake"/> gives the end.</summary>
        public Status Begin(byte endpoint, int bytes, ReadOnlySpan<byte> sent, out ulong transfer) => BeginTransfer(endpoint, bytes, sent, out transfer);

        /// <summary>
        /// Sends an endpoint <paramref name="sent"/>, or asks it for up to as much as <paramref name="into"/> holds, and waits. After
        /// <paramref name="milliseconds"/>, or when it is cancelled, it is given up, and is <see cref="Status.TimedOut"/>.
        /// </summary>
        public Status Move(byte endpoint, ReadOnlySpan<byte> sent, Span<byte> into, int milliseconds, Func<bool>? isCancelled, out int moved)
        {
            moved = 0;
            var status = BeginTransfer(endpoint, sent.Length + into.Length, sent, out var transfer);
            return status == Status.Ok ? Await(transfer, endpoint, milliseconds, isCancelled, into, out moved) : status;
        }

        /// <summary>The next of those that has ended.</summary>
        public bool TryTake(out UsbEnded? ended)
        {
            Collect();
            return _ended.TryDequeue(out ended);
        }

        public Status ClearHalt(byte endpoint) => _isOver ? Status.DeviceRemoved : Seen(_usb.ClearHalt(endpoint));

        public Status GiveUp(byte endpoint) => _isOver ? Status.DeviceRemoved : Seen(_usb.GiveUp(endpoint));

        /// <summary>One of the four that only a hub's driver may ask, and its answer.</summary>
        public Status AskBus(Func<IUsbInterface, Status> ask)
        {
            var status = _isOver ? Status.DeviceRemoved : Seen(ask(_usb));
            var result = Status.Ok;
            while (status == Status.Ok)
            {
                // It ends by itself: whatever the device does, the bus waits for it for a limited time.
                status = Seen(_usb.HubResult(out result));
                if (status == Status.Ok)
                    return result;
                if (status == Status.WouldBlock)
                    status = Wait(RequestMilliseconds);
            }

            return status;
        }

        /// <summary>Lets time pass; other transfers go on. <see cref="Status.DeviceRemoved"/> when it is over.</summary>
        public Status Pause(int milliseconds)
        {
            var end = _milliseconds() + (ulong)milliseconds;
            for (var now = _milliseconds(); now < end && !_isOver; now = _milliseconds())
                Wait((int)(end - now));
            return _isOver ? Status.DeviceRemoved : Status.Ok;
        }

        /// <summary>Until something has ended, at most so long. It may have been anything, or nothing: whoever waits looks.</summary>
        public Status Wait(int milliseconds)
        {
            if (!_isOver)
                _changed.Wait((ulong)milliseconds * NanosecondsPerMillisecond, out _);
            Collect();
            return _isOver ? Status.DeviceRemoved : Status.Ok;
        }

        private Status Begin()
        {
            var signal = _changed.ForSignalling(out var status);
            if (status != Status.Ok)
                return status;
            status = _usb.Open(signal, EndedBit, out var speed, out var depth, out var bytes);
            signal.Close();
            Speed = speed;
            Depth = depth;
            var all = new byte[status == Status.Ok ? (int)bytes : 0];
            for (var at = 0; status == Status.Ok && at < all.Length;)
            {
                status = _usb.ReadDescriptors((uint)at, out var part);
                if (status != Status.Ok || part.Length == 0 || part.Length > all.Length - at)
                    return status == Status.Ok ? Status.DeviceError : status;
                part.AsSpan().CopyTo(all.AsSpan(at));
                at += part.Length;
            }

            Descriptors = all;
            return status;
        }

        private Status Request(byte type, byte request, uint value, uint index, byte[] sent, int bytes, out byte[] said)
        {
            said = new byte[0];
            if (_isOver)
                return Status.DeviceRemoved;
            var setup = type | (ulong)request << 8 | (ulong)(value & 0xFFFF) << 16 | (ulong)(index & 0xFFFF) << 32 | (ulong)bytes << 48;
            var memory = default(MemoryObject);
            var status = Status.Ok;
            if (bytes != 0)
                memory = Memory(sent, bytes, out status);
            ulong transfer = 0;
            if (status == Status.Ok)
                status = Seen(_usb.Request(setup, memory, out transfer));
            if (status != Status.Ok)
                return status;
            var answer = new byte[sent.Length == 0 ? bytes : 0];
            status = Await(transfer, 0, RequestMilliseconds, null, answer, out var moved);
            // What was moved can also be what was sent.
            said = answer.Length == 0 ? answer : answer.AsSpan(0, moved).ToArray();
            return status;
        }

        private Status BeginTransfer(byte endpoint, int bytes, ReadOnlySpan<byte> sent, out ulong transfer)
        {
            transfer = 0;
            // The device may be in the middle of what was cancelled, and must not get the next thing (#233).
            if (_isOver)
                return Status.DeviceRemoved;
            var memory = Memory(sent, bytes, out var status);
            return status == Status.Ok ? Seen(_usb.Transfer(endpoint, (uint)bytes, memory, out transfer)) : status;
        }

        // Before anything else is collected. What the device sent is in `into` only after Ok.
        private Status Await(ulong transfer, byte endpoint, int milliseconds, Func<bool>? isCancelled, Span<byte> into, out int moved)
        {
            moved = 0;
            _awaited = transfer;
            _hasEnded = false;
            var end = _milliseconds() + (ulong)milliseconds;
            var isGivenUp = false;
            while (true)
            {
                Collect();
                if (_hasEnded || _isOver)
                    break;
                var now = _milliseconds();
                if (now < end && (isGivenUp || isCancelled == null || !isCancelled()))
                {
                    Wait((int)(end - now));
                    continue;
                }

                // It ends all the same, only soon.
                if (!isGivenUp)
                    GiveUp(endpoint);
                isGivenUp = true;
                end = now + RequestMilliseconds;
            }

            _awaited = 0;
            var pages = _pages;
            _pages = null;
            var status = _hasEnded ? _result : Status.DeviceRemoved;
            if (status == Status.Ok && into.Length == 0)
                moved = _moved;
            else if (status == Status.Ok && pages != null && _moved <= into.Length)
                status = pages.Read(0, into.Slice(0, moved = _moved));
            pages?.Close();
            return status;
        }

        private static MemoryObject Memory(ReadOnlySpan<byte> sent, int bytes, out Status status)
        {
            var pages = PageBuffer.Allocate(bytes == 0 ? 1 : (bytes + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out status);
            if (pages == null)
                return default;
            status = pages.Write(0, sent);
            return pages.Detach();
        }

        private void Collect()
        {
            while (!_isOver)
            {
                if (Seen(_usb.NextEnded(out var transfer, out var result, out var moved, out var buffer)) != Status.Ok)
                {
                    // It came, but was cancelled at that moment.
                    if (buffer.IsValid)
                        buffer.Close();
                    return;
                }

                var pages = buffer.IsValid ? PageBuffer.Open(buffer, out var opened) : null;
                if (pages == null && buffer.IsValid)
                    buffer.Close();
                if (transfer == _awaited)
                {
                    _hasEnded = true;
                    _result = result;
                    _moved = (int)moved;
                    _pages = pages;
                    continue;
                }

                var length = pages != null && moved <= (uint)pages.Length ? (int)moved : 0;
                var data = new byte[SizeFor(length)];
                if (length != 0)
                    pages!.Read(0, data.AsSpan(0, length));
                pages?.Close();
                _ended.Enqueue(new UsbEnded(transfer, result, data, length));
            }
        }

        // Few sizes for whatever comes: each that is used takes 256 KiB of the heap for good.
        private static int SizeFor(int length)
        {
            var size = LeastArray;
            while (size < length)
                size *= 2;
            return length == 0 ? 0 : size;
        }

        private Status Seen(Status status)
        {
            // The bus's driver was killed: this one gets the device again, as a new one.
            if (status is Status.DeviceRemoved or Status.PeerDied or Status.InvalidHandle)
                _isOver = true;
            return _isOver ? Status.DeviceRemoved : status;
        }
    }

    /// <summary>How a transfer ended.</summary>
    internal sealed class UsbEnded
    {
        private readonly byte[] _data;
        private readonly int _length;

        public UsbEnded(ulong transfer, Status result, byte[] data, int length)
        {
            _data = data;
            _length = length;
            Transfer = transfer;
            Result = result;
        }

        public ulong Transfer { get; }

        public Status Result { get; }

        /// <summary>What was moved: from the device, or to it.</summary>
        public ReadOnlySpan<byte> Data => _data.AsSpan(0, _length);
    }
}
