#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.Drivers.Usb.Hid
{
    /// <summary>One keyboard, mouse, or both (#83): sets it up, and reads its reports until it is gone.</summary>
    internal sealed class HidDevice
    {
        private const byte FromInterface = 0x81;
        private const byte ToInterface = 0x21;                  // class requests
        private const byte GetDescriptor = 6;
        private const byte SetIdle = 0x0A;
        private const byte SetProtocol = 0x0B;
        private const uint BootProtocol = 0;
        private const uint ReportProtocol = 1;

        private const byte EndpointDescriptor = 5;
        private const byte HidDescriptor = 0x21;
        private const byte ReportDescriptor = 0x22;
        private const byte BootSubclass = 1;
        private const byte KeyboardProtocol = 1;
        private const byte MouseProtocol = 2;

        private const int MaxFailures = 5;
        private const int RetryMilliseconds = 20;
        private const int SlowRetryMilliseconds = 1000;
        private const int IdleMilliseconds = 1000;

        private readonly UsbLink _link;
        private readonly IInput _input;
        private readonly Action<string> _log;
        private byte _endpoint;
        private int _packet;
        private bool _isBoot;
        private int _reportBytes;                               // the report descriptor's length

        public HidDevice(UsbLink link, IInput input, Action<string> log)
        {
            _link = link;
            _input = input;
            _log = log;
        }

        /// <summary>Until the device is gone, or the link is cancelled. At the end it holds nothing.</summary>
        public void Run()
        {
            var layout = SetUp();
            if (layout == null || _link.IsOver)
                return;
            var decoder = new HidDecoder(layout, _input);
            Work(decoder, layout.MaxBytes);
            decoder.Release();
        }

        private HidLayout? SetUp()
        {
            var own = _link.Descriptors;
            if (own.Length < 9 || !Find(own))
            {
                _log("it has no reports to read");
                return null;
            }

            uint number = own[2];
            var protocol = own[6] == BootSubclass ? own[7] : (byte)0;
            HidLayout? layout = null;
            if (_reportBytes is > 0 and <= HidLayout.MaxDescriptorBytes
                && _link.Read(FromInterface, GetDescriptor, (uint)ReportDescriptor << 8, number, _reportBytes, out var said) == Status.Ok && said.Length == _reportBytes)
                layout = HidLayout.Read(said);
            if (_link.IsOver)
                return null;
            _isBoot = (layout == null || !IsOfUse(layout)) && protocol is KeyboardProtocol or MouseProtocol;
            if (_isBoot)
                layout = Choose() != Status.Ok ? null : protocol == KeyboardProtocol ? HidLayout.BootKeyboard : HidLayout.BootMouse;

            if (layout == null || !IsOfUse(layout))
            {
                if (!_link.IsOver)
                    _log(layout == null ? "what it reports cannot be read" : "it has neither keys nor a pointer");
                return null;
            }

            // It should be so from the start, and some refuse to be told (§7.2.6).
            if (!_isBoot)
                Choose();
            StayQuiet();
            if (!_link.IsOver)
                _log((layout.HasKeys ? layout.HasPointer ? "keyboard and mouse" : "keyboard" : "mouse") + (_isBoot ? ", boot protocol" : string.Empty));
            return layout;
        }

        // The protocol, which only a device that also has the simple one knows.
        private Status Choose() =>
            _link.Descriptors[6] == BootSubclass ? _link.Send(ToInterface, SetProtocol, _isBoot ? BootProtocol : ReportProtocol, _link.Descriptors[2]) : Status.Ok;

        // Only what changes: Input repeats keys itself. A device need not know this (§7.2.4).
        private void StayQuiet() => _link.Send(ToInterface, SetIdle, 0, _link.Descriptors[2]);

        private static bool IsOfUse(HidLayout layout) => layout.HasKeys || layout.HasPointer;

        // Its endpoint, and how long its report descriptor is.
        private bool Find(byte[] own)
        {
            for (var at = 0; at + 7 <= own.Length && own[at] != 0; at += own[at])
            {
                if (own[at + 1] == EndpointDescriptor && own[at] >= 7 && _packet == 0 && (own[at + 2] & 0x80) != 0 && (own[at + 3] & 3) == 3)
                {
                    _endpoint = own[at + 2];
                    _packet = (own[at + 4] | own[at + 5] << 8) & 0x7FF;
                }

                // Pairs of a kind and a length, from the sixth byte on.
                for (var i = at + 6; own[at + 1] == HidDescriptor && _reportBytes == 0 && i + 3 <= at + own[at] && i + 3 <= own.Length; i += 3)
                    _reportBytes = own[i] == ReportDescriptor ? own[i + 1] | own[i + 2] << 8 : 0;
            }

            return _packet != 0;
        }

        private void Work(HidDecoder decoder, int bytes)
        {
            // Whole packets: a device that sends more than it said would else break the transfer.
            bytes = (bytes + _packet - 1) / _packet * _packet;
            var failures = 0;
            var waiting = 0UL;
            while (!_link.IsOver)
            {
                var hasSlept = _link.Rest();
                while (_link.TryTake(out var ended))
                {
                    if (ended!.Transfer != waiting)
                        continue;
                    waiting = 0;
                    if (ended.Result == Status.Ok)
                    {
                        failures = 0;
                        decoder.Take(ended.Data);
                        continue;
                    }

                    // A release may be lost with it.
                    decoder.Release();
                    if (++failures == MaxFailures)
                        _log("its reports do not arrive: " + ((ulong)ended.Result).ToString() + "; still trying");
                    _link.Pause(failures < MaxFailures ? RetryMilliseconds : SlowRetryMilliseconds);
                    _link.ClearHalt(_endpoint);
                }

                if (hasSlept)
                {
                    // What was held down has been let go since.
                    decoder.Release();
                    Choose();
                    StayQuiet();
                }

                if (waiting == 0 && _link.Begin(_endpoint, bytes, null, out waiting) != Status.Ok)
                {
                    waiting = 0;
                    _link.Pause(SlowRetryMilliseconds);
                    continue;
                }

                _link.Wait(IdleMilliseconds);
            }
        }
    }
}
