#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Drivers.Usb;

namespace DotOS.Drivers.Net
{
    internal enum UsbTransferKind
    {
        Read,
        Send,
        Notice,
    }

    /// <summary>The transfers that a USB network card's driver has begun and not seen the end of (#87).</summary>
    internal sealed class UsbBegun
    {
        private const int EndMilliseconds = 5_000;
        private const int WaitMilliseconds = 100;

        private readonly UsbLink _link;
        private readonly Dictionary<ulong, Pending> _pending = new Dictionary<ulong, Pending>();

        public UsbBegun(UsbLink link) => _link = link;

        /// <param name="frames">That it sends.</param>
        public Status Begin(UsbTransferKind kind, byte endpoint, int bytes, ReadOnlySpan<byte> sent = default, int frames = 0)
        {
            var status = _link.Begin(endpoint, bytes, sent, out var transfer);
            if (status == Status.Ok)
                _pending[transfer] = new Pending(kind, frames);
            return status;
        }

        /// <summary>One that ended; those of before <see cref="EndAll"/> are passed over.</summary>
        public bool TryTake(out UsbEnded? ended, out UsbTransferKind kind, out int frames)
        {
            while (_link.TryTake(out ended))
            {
                if (!_pending.TryGetValue(ended!.Transfer, out var pending))
                    continue;
                _pending.Remove(ended.Transfer);
                kind = pending.Kind;
                frames = pending.Frames;
                return true;
            }

            kind = default;
            frames = 0;
            return false;
        }

        /// <summary>Gives up all of them, which then soon end. An endpoint of 0 is none.</summary>
        public Status EndAll(byte first, byte second, byte third = 0)
        {
            if (_pending.Count != 0)
            {
                _link.GiveUp(first);
                _link.GiveUp(second);
                if (third != 0)
                    _link.GiveUp(third);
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
            return _link.IsOver ? Status.DeviceRemoved : Status.Ok;
        }

        private readonly struct Pending
        {
            public Pending(UsbTransferKind kind, int frames)
            {
                Kind = kind;
                Frames = frames;
            }

            public UsbTransferKind Kind { get; }

            public int Frames { get; }
        }
    }
}
