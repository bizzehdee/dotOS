#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Drivers.Usb;

namespace DotKernel.Drivers.Block.UsbStorage
{
    /// <summary>
    /// Commands to a device and their answers (#84; USB Mass Storage Bulk-Only Transport 1.0): a wrapper with the command, the data, and a
    /// wrapper with how it went. One at a time. Whatever goes out of step, both sides start afresh before the next.
    /// </summary>
    internal sealed class BulkTransport
    {
        private const byte ToInterface = 0x21;
        private const byte FromInterface = 0xA1;
        private const byte ResetRequest = 0xFF;
        private const byte MaxUnitRequest = 0xFE;
        private const int LastUnit = 15;

        private const uint CommandSignature = 0x4342_5355;
        private const uint StatusSignature = 0x5342_5355;
        private const int CommandBytes = 31;
        private const int StatusBytes = 13;
        private const int CommandAt = 15;
        private const byte FromDevice = 0x80;
        private const byte Passed = 0;
        private const byte Failed = 1;

        private const byte EndpointDescriptor = 5;
        private const byte Bulk = 2;

        private readonly UsbLink _link;
        private readonly byte _interface;
        private readonly byte _in;
        private readonly byte _out;
        private readonly byte[] _command = new byte[CommandBytes];
        private readonly byte[] _status = new byte[StatusBytes];
        private uint _tag;

        private BulkTransport(UsbLink link, byte number, byte endpointIn, byte endpointOut)
        {
            _link = link;
            _interface = number;
            _in = endpointIn;
            _out = endpointOut;
        }

        /// <summary>Null when the interface lacks one of the two endpoints.</summary>
        public static BulkTransport? Open(UsbLink link)
        {
            var own = link.Descriptors;
            byte endpointIn = 0;
            byte endpointOut = 0;
            for (var at = 0; at + 7 <= own.Length && own[at] != 0; at += own[at])
            {
                if (own[at + 1] != EndpointDescriptor || own[at] < 7 || (own[at + 3] & 3) != Bulk)
                    continue;
                var address = own[at + 2];
                if ((address & FromDevice) != 0 && endpointIn == 0)
                    endpointIn = address;
                else if ((address & FromDevice) == 0 && endpointOut == 0)
                    endpointOut = address;
            }

            return endpointIn == 0 || endpointOut == 0 || own.Length < 9 ? null : new BulkTransport(link, own[2], endpointIn, endpointOut);
        }

        /// <summary>The number of the last unit. A device with one need not know the question (§3.2).</summary>
        public int FindLastUnit() =>
            _link.Read(FromInterface, MaxUnitRequest, 0, _interface, 1, out var said) == Status.Ok && said.Length == 1 && said[0] <= LastUnit ? said[0] : 0;

        /// <summary>
        /// A command with the data it sends, or with room for what it reads. <see cref="Status.DeviceError"/> when the unit says that it
        /// failed, and has the reason; <see cref="Status.TimedOut"/> when the two sides did not understand each other, or it was cancelled.
        /// </summary>
        /// <param name="moved">How much of the data counts.</param>
        public Status Run(byte unit, ReadOnlySpan<byte> command, ReadOnlySpan<byte> sent, Span<byte> into, int milliseconds, Func<bool>? isCancelled, out int moved)
        {
            moved = 0;
            var bytes = sent.Length + into.Length;
            var wrapper = _command.AsSpan();
            wrapper.Clear();
            Numbers.WriteLow(wrapper, 0, CommandSignature);
            Numbers.WriteLow(wrapper, 4, ++_tag);
            Numbers.WriteLow(wrapper, 8, (uint)bytes);
            wrapper[12] = into.Length != 0 ? FromDevice : (byte)0;
            wrapper[13] = unit;
            wrapper[14] = (byte)command.Length;
            command.CopyTo(wrapper.Slice(CommandAt));
            var status = _link.Move(_out, wrapper, default, milliseconds, isCancelled, out _);
            if (status != Status.Ok)
                return StartAfresh(status);

            var got = 0;
            if (bytes != 0)
            {
                var endpoint = into.Length != 0 ? _in : _out;
                status = _link.Move(endpoint, sent, into, milliseconds, isCancelled, out got);
                // It has no more, or wants no more, and says how it went all the same (§6.7.2, §6.7.3).
                if (status == Status.DeviceError)
                    _link.ClearHalt(endpoint);
                else if (status != Status.Ok)
                    return StartAfresh(status);
            }

            status = ReadStatus(milliseconds, isCancelled, out var length);
            if (status != Status.Ok)
                return StartAfresh(status);
            var said = _status.AsSpan();
            var left = Numbers.ReadLow(said, 8);
            if (length != StatusBytes || Numbers.ReadLow(said, 0) != StatusSignature || Numbers.ReadLow(said, 4) != _tag
                || said[12] > Failed || left > (uint)bytes)
                return StartAfresh(Status.TimedOut);
            // What it left out it may have filled up with anything.
            var counted = bytes - (int)left;
            moved = into.Length != 0 && got < counted ? got : counted;
            return said[12] == Passed ? Status.Ok : Status.DeviceError;
        }

        private Status ReadStatus(int milliseconds, Func<bool>? isCancelled, out int length)
        {
            var status = _link.Move(_in, default, _status, milliseconds, isCancelled, out length);
            // Once more after a halt (§5.3.3), and after the empty packet with which some end their data.
            if (status == Status.DeviceError)
                _link.ClearHalt(_in);
            else if (status != Status.Ok || length != 0)
                return status;
            return _link.Move(_in, default, _status, milliseconds, isCancelled, out length);
        }

        // Reset recovery (§5.3.4).
        private Status StartAfresh(Status why)
        {
            if (_link.IsOver)
                return Status.DeviceRemoved;
            _link.Send(ToInterface, ResetRequest, 0, _interface);
            _link.ClearHalt(_in);
            _link.ClearHalt(_out);
            return _link.IsOver ? Status.DeviceRemoved : why == Status.QuotaExceeded ? why : Status.TimedOut;
        }
    }
}
