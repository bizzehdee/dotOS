#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Usb
{
    /// <summary>
    /// A class driver's side of its <see cref="IUsbInterface"/> (#82), for one thread: requests are waited for, and transfers that were begun
    /// go on beside them. Once the device is gone, or <see cref="Cancel"/> was called, everything is <see cref="Status.DeviceRemoved"/>.
    /// </summary>
    internal sealed class UsbLink
    {
        public const int RequestMilliseconds = 5_000;

        private const ulong EndedBit = 1;
        private const ulong CancelBit = 2;
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private readonly IUsbInterface _usb;
        private readonly Func<ulong> _milliseconds;
        private readonly Notification _changed;
        private readonly Queue<UsbEnded> _ended = new Queue<UsbEnded>();
        private ulong _request;                                 // the one that is waited for, or 0
        private UsbEnded? _answer;
        private volatile bool _isOver;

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

        /// <summary>Once no thread uses it.</summary>
        public void Close() => _changed.Close();

        /// <summary>A control request (USB 2.0 §9.3) without data, or with <paramref name="sent"/>.</summary>
        public Status Send(byte type, byte request, uint value, uint index, byte[]? sent = null) => Request(type, request, value, index, sent ?? new byte[0], sent?.Length ?? 0, out _);

        /// <summary>One that has the device send up to <paramref name="bytes"/>; it can be less.</summary>
        public Status Read(byte type, byte request, uint value, uint index, int bytes, out byte[] said) => Request(type, request, value, index, new byte[0], bytes, out said);

        /// <summary>Asks an endpoint for up to so many bytes, or sends it <paramref name="sent"/>. <see cref="TryTake"/> gives the end.</summary>
        public Status Begin(byte endpoint, int bytes, byte[]? sent, out ulong transfer)
        {
            transfer = 0;
            var memory = Memory(sent ?? new byte[0], bytes, out var status);
            return status == Status.Ok ? Seen(_usb.Transfer(endpoint, (uint)bytes, memory, out transfer)) : status;
        }

        /// <summary>The next of those that has ended.</summary>
        public bool TryTake(out UsbEnded? ended)
        {
            Collect();
            return _ended.TryDequeue(out ended);
        }

        public Status ClearHalt(byte endpoint) => Seen(_usb.ClearHalt(endpoint));

        public Status GiveUp(byte endpoint) => Seen(_usb.GiveUp(endpoint));

        /// <summary>One of the four that only a hub's driver may ask, and its answer.</summary>
        public Status AskBus(Func<IUsbInterface, Status> ask)
        {
            var status = Seen(ask(_usb));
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
            var setup = type | (ulong)request << 8 | (ulong)(value & 0xFFFF) << 16 | (ulong)(index & 0xFFFF) << 32 | (ulong)bytes << 48;
            var memory = default(MemoryObject);
            var status = Status.Ok;
            if (bytes != 0)
                memory = Memory(sent, bytes, out status);
            if (status == Status.Ok)
                status = Seen(_usb.Request(setup, memory, out _request));
            if (status != Status.Ok)
                return status;
            _answer = null;
            var end = _milliseconds() + RequestMilliseconds;
            var isGivenUp = false;
            while (true)
            {
                Collect();
                if (_answer != null || _isOver)
                    break;
                var now = _milliseconds();
                if (now < end)
                {
                    Wait((int)(end - now));
                    continue;
                }

                // It ends all the same, only soon.
                if (!isGivenUp)
                    status = GiveUp(0);
                isGivenUp = true;
                end = now + RequestMilliseconds;
            }

            _request = 0;
            var answer = _answer;
            _answer = null;
            if (answer == null)
                return Status.DeviceRemoved;
            said = answer.Data;
            return answer.Result;
        }

        private static MemoryObject Memory(byte[] sent, int bytes, out Status status)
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
                    return;
                var data = new byte[0];
                var pages = buffer.IsValid ? PageBuffer.Open(buffer, out var opened) : null;
                if (pages != null && moved <= (uint)pages.Length)
                {
                    data = new byte[moved];
                    pages.Read(0, data);
                }

                if (pages != null)
                    pages.Close();
                else if (buffer.IsValid)
                    buffer.Close();
                var ended = new UsbEnded(transfer, result, data);
                if (transfer == _request)
                    _answer = ended;
                else
                    _ended.Enqueue(ended);
            }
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
        public UsbEnded(ulong transfer, Status result, byte[] data)
        {
            Transfer = transfer;
            Result = result;
            Data = data;
        }

        public ulong Transfer { get; }

        public Status Result { get; }

        /// <summary>What was moved: from the device, or to it.</summary>
        public byte[] Data { get; }
    }
}
