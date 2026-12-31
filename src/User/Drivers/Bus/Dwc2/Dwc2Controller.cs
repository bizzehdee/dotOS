#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;
using DotOS.Drivers.Block;
using DotOS.Drivers.Usb.Host;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Usb.Dwc2
{
    /// <summary>
    /// A DesignWare Hi-Speed USB 2.0 On-The-Go controller as a host (#132), and its only port; the transfers are in <see cref="Dwc2Channels"/>. One thread
    /// does everything (<see cref="Run"/>). One that does not do as it is told is reset and set up again: only then is the memory that it was given the
    /// driver's again.
    /// </summary>
    internal sealed class Dwc2Controller
    {
        // Of the FIFOs, in words. The BCM2835 has room for more (Linux: drivers/usb/dwc2/params.c).
        private const uint ReceiveWords = 774;
        private const uint TransmitWords = 256;
        private const uint PeriodicWords = 512;

        private const uint OwnDma = 2;                          // of the architectures in GHWCFG2
        private const uint FirstDeviceOnly = 3;                 // of the modes there
        private const uint LastDeviceOnly = 4;
        private const int LeastChannels = 4;

        private const uint SpeedFull = 1;
        private const uint SpeedLow = 2;
        private const uint FastFrameClocks = 7_500;             // 125 µs of the PHY's 60 MHz
        private const uint FrameClocks = 60_000;

        private const int ResetMilliseconds = 100;
        private const int ModeMilliseconds = 200;               // it takes 25 at least
        private const int HaltMilliseconds = 100;
        private const int AnswerMilliseconds = 5_000;
        private const int PortMilliseconds = 1_000;
        private const int SteadyMilliseconds = 100;             // how long a new connection has to last (USB 2.0 §7.1.7.3)
        private const int PortResetMilliseconds = 60;           // at least 50 (§7.1.7.5)
        private const int RecoveryMilliseconds = 10;
        private const int LookMilliseconds = 1_000;
        private const int MaxFailures = 3;

        private readonly RegisterBlock _registers;
        private readonly IUsbHost _host;
        private readonly CompletionWait _wait;
        private readonly Dwc2Channels _channels;
        private readonly UsbDevices _devices;
        private readonly int _channelCount;
        private readonly RootPort _port = new RootPort(1, false, 0);
        private readonly PostedWork _posted;
        private readonly Queue<Action> _later = new Queue<Action>();
        private bool _isNewConnection;
        private int _resets;

        private Dwc2Controller(RegisterBlock registers, IUsbHost host, Func<ulong, Status> interrupt, DmaPages pages, DmaBuffer setups, ulong busOffset, int channels)
        {
            _registers = registers;
            _host = host;
            _channelCount = channels;
            _posted = new PostedWork(host);
            _channels = new Dwc2Channels(this, registers, host, pages, setups, busOffset, channels);
            _devices = _channels.Devices;
            _wait = new CompletionWait(milliseconds =>
            {
                var shorter = _channels!.UntilDue(milliseconds);
                var status = interrupt(shorter);
                // Whoever waits is not to think that all of the time is over.
                return status == Status.TimedOut && shorter != milliseconds ? Status.Ok : status;
            });
        }

        /// <summary>The controller has to be reset: until then it has all the memory that it was given.</summary>
        public bool IsBroken { get; set; }

        /// <summary>The eighth of a frame that it is now, or the frame when the device on the port is not a fast one.</summary>
        public uint Frame => _registers.Read32(Registers.FrameNumber) & Registers.FrameMask;

        /// <summary>
        /// <see cref="Status.NotFound"/> when there is no such controller, or it has no power; <see cref="Status.NotImplemented"/> for one that is built
        /// without what this driver needs.
        /// </summary>
        /// <param name="interrupt">Waits for at most so many milliseconds.</param>
        /// <param name="busOffset">What is added to a memory address for the controller.</param>
        public static Status Open(RegisterBlock registers, IUsbHost host, Func<ulong, Status> interrupt, ulong busOffset, out Dwc2Controller? controller)
        {
            controller = null;
            if (registers.Length < Registers.Bytes || (registers.Read32(Registers.Identity) & Registers.IdentityMask) != Registers.DesignWareUsb)
                return Status.NotFound;
            var hardware = registers.Read32(Registers.Hardware2);
            var channels = (int)(hardware >> 14 & 0xF) + 1;
            if ((hardware >> 3 & 3) != OwnDma || (hardware & 7) is >= FirstDeviceOnly and <= LastDeviceOnly || channels < LeastChannels
                || registers.Read32(Registers.Hardware3) >> 16 < ReceiveWords + TransmitWords + PeriodicWords)
                return Status.NotImplemented;
            var pages = new DmaPages(bytes =>
            {
                var buffer = host.Allocate(bytes, isLow: true);
                // The controller has 32 bits for an address, with the offset in them.
                return buffer == null || buffer.PhysicalAddress + (ulong)bytes + busOffset - 1 <= uint.MaxValue ? buffer : null;
            });
            var setups = pages.Take();
            if (setups == null)
                return Status.QuotaExceeded;
            controller = new Dwc2Controller(registers, host, interrupt, pages, setups, busOffset, channels);
            return Status.Ok;
        }

        public void Post(Action what) => _posted.Add(what);

        /// <summary>The worker: once it is not in the middle of something else, in order.</summary>
        public void Later(Action what) => _later.Enqueue(what);

        public void Cancel() => _wait.Cancel();

        /// <summary>After <see cref="Run"/> has returned: it takes its hands off all memory.</summary>
        public void Stop(bool surprise)
        {
            if (surprise)
                return;
            _registers.Write32(Registers.BusConfiguration, 0);
            _registers.Write32(Registers.Reset, Registers.ResetCore);
            CompletionWait.PollStopping(() => (_registers.Read32(Registers.Reset) & Registers.ResetCore) == 0, ResetMilliseconds);
        }

        /// <summary>Until it is cancelled, or the controller does not work any more. Then nobody has any of its devices.</summary>
        public void Run()
        {
            Work();
            _devices.Forget();
            _posted.Run();
        }

        private void Work()
        {
            while (!_wait.IsCancelled)
            {
                var isUp = SetUp();
                if (isUp)
                    _host.Log("1 port, " + _channelCount + " channels");
                if (isUp && Serve() || _wait.IsCancelled)
                    return;
                if (_resets++ == MaxFailures)
                {
                    _host.Log("the controller does not work and is not used any more");
                    Stop(surprise: false);
                    return;
                }

                _host.Log("the controller " + (isUp ? "failed" : "did not start") + "; resetting it");
            }
        }

        private bool SetUp()
        {
            _registers.Write32(Registers.BusConfiguration, 0);
            // An 8 bit UTMI PHY. It has to be chosen before the reset.
            var usb = _registers.Read32(Registers.UsbConfiguration)
                & ~(Registers.UlpiPhy | Registers.WidePhy | Registers.UlpiFullSpeed | Registers.UlpiClockSuspend | Registers.UlpiExternalPower | Registers.LinePulse
                    | Registers.SessionRequest | Registers.HostNegotiation | Registers.ForceDevice);
            _registers.Write32(Registers.UsbConfiguration, usb);
            if (!Reset())
                return false;
            _registers.Write32(Registers.UsbConfiguration, usb | Registers.LongestTimeout | Registers.ForceHost);
            if (!_wait.Poll(() => (_registers.Read32(Registers.Interrupts) & Registers.IsHost) != 0, ModeMilliseconds))
                return false;

            IsBroken = false;
            _later.Clear();
            _devices.Forget();
            _host.WasReset();
            _registers.Write32(Registers.Clocks, 0);
            _registers.Write32(Registers.HostConfiguration, _registers.Read32(Registers.HostConfiguration) & ~Registers.ClockAndSpeed);
            _registers.Write32(Registers.ReceiveFifo, ReceiveWords);
            _registers.Write32(Registers.TransmitFifo, TransmitWords << 16 | ReceiveWords);
            _registers.Write32(Registers.PeriodicFifo, PeriodicWords << 16 | ReceiveWords + TransmitWords);
            if (!Tell(Registers.FlushTransmit | Registers.AllTransmit, Registers.FlushTransmit) || !Tell(Registers.FlushReceive, Registers.FlushReceive) || !StopChannels())
                return false;

            _registers.Write32(Registers.Interrupts, uint.MaxValue);
            _registers.Write32(Registers.ChannelInterruptMask, (1u << _channelCount) - 1);
            _registers.Write32(Registers.InterruptMask, Wanted);
            _registers.Write32(Registers.BusConfiguration, Registers.InterruptsOn | Registers.UseDma | Registers.WaitForWrites);
            WritePort(Registers.PortPower | Registers.PortChanges);
            _port.IsPostponed = false;
            _port.IsChanged = true;
            _port.IsAsBefore = _port.Failures != 0;
            _isNewConnection = false;
            return true;
        }

        private uint Wanted => Registers.PortInterrupt | Registers.ChannelInterrupt | Registers.Disconnected | (_channels.WaitsForFrame ? Registers.StartOfFrame : 0);

        private bool Reset() =>
            _wait.Poll(() => (_registers.Read32(Registers.Reset) & Registers.BusIdle) != 0, ResetMilliseconds)
            && Tell(Registers.ResetCore, Registers.ResetCore)
            && _wait.Poll(() => (_registers.Read32(Registers.Reset) & Registers.BusIdle) != 0, ResetMilliseconds);

        private bool Tell(uint what, uint until)
        {
            _registers.Write32(Registers.Reset, what);
            Thread.Sleep(1);
            return _wait.Poll(() => (_registers.Read32(Registers.Reset) & until) == 0, ResetMilliseconds);
        }

        // Any that is on after a reset is one that whoever had the controller before has left.
        private bool StopChannels()
        {
            for (var i = 0; i < _channelCount; i++)
            {
                var at = Registers.Channels + (ulong)i * Registers.ChannelStride + Registers.Character;
                var value = _registers.Read32(at);
                if ((value & Registers.Enable) == 0)
                    continue;
                _registers.Write32(at, value & ~Registers.DirectionIn | Registers.Disable | Registers.Enable);
                if (!_wait.Poll(() => (_registers.Read32(at) & Registers.Enable) == 0, HaltMilliseconds))
                    return false;
            }

            return true;
        }

        // True when it was cancelled; false when the controller has to be reset.
        private bool Serve()
        {
            while (true)
            {
                Drain();
                if (_wait.IsCancelled)
                    return true;
                if (IsBroken)
                    return false;
                if (_later.TryDequeue(out var what))
                {
                    what();
                    continue;
                }

                _devices.CheckReservation();
                if (_port.IsChanged)
                {
                    Look();
                    continue;
                }

                if (IsBroken || _later.Count != 0)
                    continue;
                _resets = 0;
                if (!_wait.Idle(LookMilliseconds))
                    return true;
            }
        }

        private void Look()
        {
            _port.IsChanged = false;
            var value = ReadPort();
            var isConnected = (value & Registers.PortConnected) != 0;
            var isNew = _isNewConnection;
            _isNewConnection = false;
            if (_port.Device != null && (!isConnected || isNew || (value & Registers.PortEnabled) == 0))
            {
                _host.Log("port 1: the device is gone");
                _devices.Release(_port.Device);
            }

            if (isNew)
            {
                // After a reset every device looks newly plugged in: one that brings the controller down must not get to do so for ever.
                _port.Failures = _port.IsAsBefore ? _port.Failures : 0;
                _port.IsAsBefore = false;
            }

            if (IsBroken || _port.Device != null || !isConnected || _port.Failures == MaxFailures)
                return;
            if (_devices.IsReserved)
            {
                _port.IsPostponed = true;
                return;
            }

            var status = BringUp();
            if (status == Status.Ok || status == Status.DeviceRemoved)
                return;
            _port.Failures++;
            _port.IsChanged = _port.Failures < MaxFailures;
            _host.Log("port 1: the device does not work: " + ((ulong)status).ToString() + (_port.IsChanged ? "; trying again" : "; leaving it alone"));
        }

        // DeviceRemoved when something else happens at the port, which is looked at then.
        private Status BringUp()
        {
            var isMoving = Poll(() =>
            {
                Drain();
                return _port.IsChanged || IsBroken;
            }, SteadyMilliseconds);
            if (isMoving || _wait.IsCancelled)
                return Status.DeviceRemoved;
            WritePort(Registers.PortPower | Registers.PortReset);
            Thread.Sleep(PortResetMilliseconds);
            WritePort(Registers.PortPower);
            var isOn = Poll(() =>
            {
                Drain();
                return IsBroken || (ReadPort() & (Registers.PortEnabled | Registers.PortConnected)) != Registers.PortConnected;
            }, PortMilliseconds);
            var value = ReadPort();
            if (IsBroken || (value & Registers.PortConnected) == 0)
                return Status.DeviceRemoved;
            if (!isOn)
                return Status.TimedOut;
            var speed = (value >> Registers.PortSpeedShift & 3) switch
            {
                SpeedFull => UsbSpeed.Full,
                SpeedLow => UsbSpeed.Low,
                _ => UsbSpeed.High,
            };
            _registers.Write32(Registers.FrameInterval, speed == UsbSpeed.High ? FastFrameClocks : FrameClocks);
            Recover();
            // What the reset itself changed is no news.
            _port.IsChanged = _isNewConnection;
            var status = _devices.Attach(_port, null, 1, speed, out var device);
            _port.Device = device;
            if (status == Status.Ok)
                return status;
            // Off, so that it does not answer in another's place while that one has no address (USB 2.0 §9.1.1.2).
            if (!IsBroken && (ReadPort() & Registers.PortEnabled) != 0)
                WritePort(Registers.PortPower | Registers.PortEnabled);
            Drain();
            // It may only have been pulled out.
            return (ReadPort() & Registers.PortConnected) != 0 && !_isNewConnection ? status : Status.DeviceRemoved;
        }

        /// <summary>The port, if it had to wait for a hub's driver.</summary>
        public void LookAtPostponed()
        {
            _port.IsChanged |= _port.IsPostponed;
            _port.IsPostponed = false;
        }

        /// <summary>After a reset or an address, the device may take its time.</summary>
        public void Recover() => Thread.Sleep(RecoveryMilliseconds);

        public bool Poll(Func<bool> isDone, int milliseconds) => _wait.Poll(isDone, milliseconds);

        /// <summary><see cref="Status.DeviceError"/> when the controller breaks down meanwhile.</summary>
        public Status WaitFor(Func<bool> isDone)
        {
            var status = _wait.Until(() =>
            {
                Drain();
                return IsBroken || isDone();
            }, AnswerMilliseconds);
            return status == Status.Ok && IsBroken ? Status.DeviceError : status;
        }

        // Whatever has happened, and then whatever can begin.
        private void Drain()
        {
            _posted.Run();
            var state = _registers.Read32(Registers.Interrupts);
            IsBroken |= state == uint.MaxValue || (state & Registers.IsHost) == 0;
            if (IsBroken)
                return;
            _registers.Write32(Registers.Interrupts, state & (Registers.StartOfFrame | Registers.Disconnected));
            if ((state & (Registers.PortInterrupt | Registers.Disconnected)) != 0)
                TakePort((state & Registers.Disconnected) != 0);
            if ((state & Registers.ChannelInterrupt) != 0)
                _channels.Take(_registers.Read32(Registers.ChannelInterrupts));
            if (IsBroken)
                return;
            _channels.Hand();
            _registers.Write32(Registers.InterruptMask, Wanted);
        }

        private void TakePort(bool isGone)
        {
            var value = _registers.Read32(Registers.Port);
            WritePort(value & Registers.PortPower | value & Registers.PortReset | value & Registers.PortChanges);
            _isNewConnection |= (value & Registers.PortConnectionChange) != 0;
            if ((value & Registers.PortOverCurrentChange) != 0 && (value & Registers.PortOverCurrent) != 0)
                _host.Log("port 1: a device takes too much power");
            // It has no power any more, or gets it back.
            if ((value & Registers.PortOverCurrentChange) != 0 && (value & Registers.PortOverCurrent) == 0)
                WritePort(Registers.PortPower);
            _port.IsChanged |= isGone || (value & (Registers.PortConnectionChange | Registers.PortOverCurrentChange)) != 0
                || (value & (Registers.PortEnableChange | Registers.PortEnabled)) == Registers.PortEnableChange;
        }

        private uint ReadPort() => _registers.Read32(Registers.Port);

        // All that is not in it is off, or stays as it is: the bits that report a change, and the one for a port that is on, are cleared by writing them.
        private void WritePort(uint value) => _registers.Write32(Registers.Port, value);
    }
}
