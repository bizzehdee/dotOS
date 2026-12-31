#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;
using DotOS.Drivers.Usb.Host;
using DotOS.Interfaces;

namespace DotOS.Drivers.Usb.Dwc2
{
    /// <summary>
    /// What a DWC2 controller does for its devices (#132). It has a few channels, each good for some packets of one endpoint, and keeps nothing else: which
    /// pipe gets one when, what comes next in a transfer, and when a packet is repeated, is all decided here.
    /// </summary>
    /// <remarks>
    /// A slow device behind a fast hub is reached in two halves (USB 2.0 §11.14 to §11.20): the hub is given the packet, and is asked later what came of
    /// it. For an interrupt endpoint both have to be in the right eighths of a frame.
    /// </remarks>
    internal sealed class Dwc2Channels : IUsbController
    {
        public const int MostDevices = 64;

        private const int SetupStride = 64;                     // for each channel's 8 bytes a cache line of their own
        private const int MostErrors = 3;
        private const int MostQuickNaks = 3;
        private const int ReservedChannels = 2;                 // bulk endpoints may have nothing to say for ever, and keep theirs meanwhile
        private const int HaltMilliseconds = 100;
        private const int FrameMilliseconds = 3;                // a channel for an interrupt endpoint ends by itself within a frame
        private const int LastStart = 3;                        // of a frame's eighths, so that the second half is in the same frame
        private const uint SecondHalfAfter = 2;
        private const uint LastSecondHalf = 5;
        private const uint SecondHalfTries = 24;                // eighths of a frame, for what is not an interrupt endpoint

        private readonly Dwc2Controller _controller;
        private readonly RegisterBlock _registers;
        private readonly IUsbHost _host;
        private readonly DmaBuffer _setups;
        private readonly ulong _busOffset;
        private readonly Dwc2Pipe?[] _channels;
        private readonly bool[] _addresses = new bool[MostDevices + 1];
        private readonly List<Dwc2Pipe> _busy = new List<Dwc2Pipe>();       // those with something to do
        private int _next;

        public Dwc2Channels(Dwc2Controller controller, RegisterBlock registers, IUsbHost host, DmaPages pages, DmaBuffer setups, ulong busOffset, int channels)
        {
            _controller = controller;
            _registers = registers;
            _host = host;
            _setups = setups;
            _busOffset = busOffset;
            _channels = new Dwc2Pipe?[channels];
            Devices = new UsbDevices(this, host, pages, MostDevices);
        }

        public UsbDevices Devices { get; }

        public bool IsBroken
        {
            get => _controller.IsBroken;
            set => _controller.IsBroken = value;
        }

        /// <summary>A pipe waits for a part of a frame.</summary>
        public bool WaitsForFrame { get; private set; }

        public void Post(Action what) => _controller.Post(what);

        public void Later(Action what) => _controller.Later(what);

        public Status WaitFor(Func<bool> isDone) => _controller.WaitFor(isDone);

        public void LookAtPostponed() => _controller.LookAtPostponed();

        // A device's slot is its address too.
        public Status Enter(UsbDevice device)
        {
            var slot = 1;
            while (slot <= MostDevices && _addresses[slot])
                slot++;
            if (slot > MostDevices)
                return Status.QuotaExceeded;
            _addresses[slot] = true;
            device.Slot = (uint)slot;
            device.Pipes[UsbPipe.DefaultIndex] = new Dwc2Pipe(device, null);
            return Status.Ok;
        }

        public Status Address(UsbDevice device)
        {
            var status = Devices.Request(device, UsbTransfer.OwnRequest(UsbRequest.Of(0, UsbRequest.SetAddress, device.Slot, 0, 0)));
            if (status != Status.Ok)
                return status;
            device.HasAddress = true;
            _controller.Recover();
            return Status.Ok;
        }

        public uint AddressOf(UsbDevice device) => device.HasAddress ? device.Slot : 0;

        public Status UpdateDefault(UsbDevice device) => Status.Ok;

        public UsbPipe? Open(UsbDevice device, UsbEndpoint endpoint) => new Dwc2Pipe(device, endpoint);

        public Status Configure(UsbDevice device)
        {
            foreach (var pipe in device.Pipes)
            {
                if (pipe is Dwc2Pipe own)
                    own.IsOdd = false;
            }

            return Status.Ok;
        }

        public Status SetHub(UsbDevice device) => Status.Ok;

        public bool Leave(UsbDevice device)
        {
            foreach (var pipe in device.Pipes)
            {
                if (pipe != null && !Halt(pipe))
                    return false;
            }

            _addresses[device.Slot] = false;
            return true;
        }

        public void Forget()
        {
            foreach (var pipe in _busy)
                pipe.Channel = -1;
            _busy.Clear();
            Array.Clear(_channels, 0, _channels.Length);
            Array.Clear(_addresses, 0, _addresses.Length);
            WaitsForFrame = false;
        }

        public bool Halt(UsbPipe pipe)
        {
            var own = (Dwc2Pipe)pipe;
            if (IsBroken)
                return false;
            var channel = own.Channel;
            if (channel >= 0 && !IsOver(channel, own.IsInterrupt && !IsInHalves(own) ? FrameMilliseconds : 0))
            {
                Write(channel, Registers.Character, Read(channel, Registers.Character) | Registers.Enable | Registers.Disable);
                if (!IsOver(channel, HaltMilliseconds))
                {
                    _host.Log("a channel does not stop");
                    IsBroken = true;
                    return false;
                }
            }

            // The device counts what went through until now.
            if (channel >= 0)
                Take(own, Read(channel, Registers.Happened));
            Release(own);
            return true;
        }

        public Status Continue(UsbPipe pipe, bool isAfresh)
        {
            if (isAfresh)
                ((Dwc2Pipe)pipe).IsOdd = false;
            return Status.Ok;
        }

        // The next follows as soon as the one before has ended, on the same thread.
        public bool HasRoom(UsbPipe pipe, UsbTransfer next) => pipe.Active.Count == 0;

        public void Put(UsbPipe pipe, UsbTransfer transfer) => ((Dwc2Pipe)pipe).Begin(transfer);

        public void Start(UsbPipe pipe)
        {
            // It gets a channel when the worker has seen to what is over.
            if (!_busy.Contains((Dwc2Pipe)pipe))
                _busy.Add((Dwc2Pipe)pipe);
        }

        public void Use(UsbDevice device)
        {
        }

        public bool Wake(UsbDevice device) => !device.IsGone;

        public void LookForIdle(UsbDevice device)
        {
        }

        /// <summary>What the channels in <paramref name="which"/> have come to.</summary>
        public void Take(uint which)
        {
            for (var i = 0; i < _channels.Length && !IsBroken; i++)
            {
                if ((which >> i & 1) == 0)
                    continue;
                var happened = Read(i, Registers.Happened);
                if ((happened & Registers.Halted) == 0)
                    continue;
                if (_channels[i] is { } pipe)
                    End(pipe, happened);
                else
                    Write(i, Registers.Happened, Registers.AllHappened);
            }
        }

        /// <summary>Gives the free channels to those that are due.</summary>
        public void Hand()
        {
            WaitsForFrame = false;
            var now = _host.Milliseconds;
            for (var i = 0; i < _busy.Count && !IsBroken; i++)
            {
                var pipe = _busy[(_next + i) % _busy.Count];
                if (pipe.Channel >= 0 || pipe.DueAt > now || pipe.Active.Count == 0)
                    continue;
                if (IsInHalves(pipe) && pipe.IsInterrupt && !IsTheFrame(pipe))
                {
                    WaitsForFrame |= pipe.WaitsForFrame;
                    continue;
                }

                var channel = FindChannel(pipe);
                if (channel < 0)
                {
                    // It is the first the next time.
                    _next = (_next + i) % _busy.Count;
                    if (pipe.IsInterrupt || pipe.Endpoint == null)
                        return;
                    continue;
                }

                pipe.Channel = channel;
                _channels[channel] = pipe;
                if (Send(pipe, pipe.Active[0]))
                    continue;
                // Its data cannot be given to the controller. This takes it out of the list.
                Release(pipe);
                Devices.Transfers.Fail(pipe, isStall: false);
                i--;
            }
        }

        /// <summary>How long until one that waits is due, at most <paramref name="milliseconds"/>.</summary>
        public ulong UntilDue(ulong milliseconds)
        {
            var now = _host.Milliseconds;
            foreach (var pipe in _busy)
            {
                if (pipe.Channel >= 0 || pipe.DueAt <= now || pipe.DueAt - now >= milliseconds)
                    continue;
                milliseconds = pipe.DueAt - now;
            }

            return milliseconds;
        }

        private static bool IsInHalves(Dwc2Pipe pipe) => pipe.Device.Translator != null;

        // For an interrupt endpoint behind a fast hub. A channel that is enabled now acts in the next eighth.
        private bool IsTheFrame(Dwc2Pipe pipe)
        {
            var next = _controller.Frame + 1 & Registers.FrameMask;
            if (pipe.IsSecondHalf)
            {
                var since = next - pipe.StartedIn & Registers.FrameMask;
                if (since > LastSecondHalf)
                {
                    // Too late: the hub has thrown it away.
                    NextTime(pipe);
                    return false;
                }

                pipe.WaitsForFrame = since < SecondHalfAfter;
            }
            else
            {
                pipe.WaitsForFrame = (next & 7) > LastStart;
            }

            return !pipe.WaitsForFrame;
        }

        private int FindChannel(Dwc2Pipe pipe)
        {
            var free = -1;
            var count = 0;
            for (var i = 0; i < _channels.Length; i++)
            {
                if (_channels[i] != null)
                    continue;
                free = i;
                count++;
            }

            return pipe.Endpoint is { IsInterrupt: false } && count <= ReservedChannels ? -1 : free;
        }

        // False when it is not possible: the controller writes whole packets, and only to addresses that are a multiple of 4.
        private bool Send(Dwc2Pipe pipe, UsbTransfer transfer)
        {
            var packet = pipe.PacketBytes;
            var isIn = pipe.Stage == Stage.Data ? transfer.IsIn : pipe.Stage == Stage.Status && !(transfer.IsIn && transfer.Bytes != 0);
            var bytes = 0;
            var packets = 1;
            ulong address = _setups.PhysicalAddress;
            if (pipe.Stage == Stage.Setup)
            {
                var at = pipe.Channel * SetupStride;
                _setups.Write64(at, transfer.Setup);
                _setups.SyncForDevice(at, 8);
                address += (ulong)at;
                bytes = 8;
            }
            else if (pipe.Stage == Stage.Data && transfer.Bytes != 0)
            {
                var inPage = pipe.Done % DmaPages.PageBytes;
                var room = DmaPages.PageBytes - inPage;
                var left = transfer.Bytes - pipe.Done;
                // The rest of the page, but of an interrupt endpoint no more than it takes in one go.
                var most = IsInHalves(pipe) ? 1 : pipe.IsInterrupt ? pipe.Endpoint!.Burst + 1 : room / packet;
                bytes = left < room ? left : room;
                packets = (bytes + packet - 1) / packet;
                if (packets > most)
                    packets = most;
                if (packets * packet < bytes || isIn)
                    bytes = packets * packet;
                if (packets == 0 || bytes > room || (inPage & 3) != 0)
                    return false;
                address = transfer.Pages[pipe.Done / DmaPages.PageBytes].PhysicalAddress + (ulong)inPage;
            }

            var channel = pipe.Channel;
            pipe.Bytes = bytes;
            pipe.Packets = packets;
            var id = pipe.Stage == Stage.Setup ? Registers.Setup : pipe.Stage == Stage.Status || pipe.IsOdd ? Registers.Data1 : Registers.Data0;
            var size = (uint)packets << Registers.PacketsShift | id << Registers.PacketIdShift;
            // What is sent went with the first half.
            if (isIn || !pipe.IsSecondHalf)
                size |= (uint)bytes;
            if (pipe.NeedsPing && !isIn && pipe.Stage != Stage.Setup)
                size |= Registers.Ping;
            pipe.NeedsPing = false;

            var device = pipe.Device;
            var split = 0u;
            if (IsInHalves(pipe))
                split = Registers.IsSplit | Registers.WholePacket | AddressOf(device.Translator!) << Registers.HubShift | device.TranslatorPort | (pipe.IsSecondHalf ? Registers.Complete : 0);
            var type = pipe.Endpoint == null ? Registers.Control : pipe.IsInterrupt ? Registers.Interrupt : Registers.Bulk;
            // Of an interrupt endpoint's half: how often the controller may repeat it at once.
            var inOneFrame = !pipe.IsInterrupt ? 1u : split != 0 ? 3u : (uint)packets;
            var character = (uint)packet | (uint)(pipe.Endpoint?.Address & 0xF ?? 0) << Registers.EndpointShift | (isIn ? Registers.DirectionIn : 0)
                | (device.Speed == UsbSpeed.Low ? Registers.LowSpeed : 0) | type << Registers.TypeShift | inOneFrame << Registers.PacketsAFrameShift | AddressOf(device) << Registers.AddressShift;
            var now = _controller.Frame;
            var next = now + 1 & Registers.FrameMask;
            // Only an interrupt endpoint's waits for the next.
            if (!pipe.IsSecondHalf)
                pipe.StartedIn = pipe.IsInterrupt ? next : now;
            if (pipe.IsInterrupt && (next & 1) != 0)
                character |= Registers.OddFrame;

            Write(channel, Registers.Happened, Registers.AllHappened);
            Write(channel, Registers.HappenedMask, Registers.Halted);
            Write(channel, Registers.Split, split);
            Write(channel, Registers.Size, size);
            Write(channel, Registers.Address, (uint)(address + _busOffset));
            Interlocked.MemoryBarrier();                        // the data before the channel
            Write(channel, Registers.Character, character | Registers.Enable);
            return true;
        }

        // A channel has stopped. Several things may have happened: what is looked at first is what counts.
        private void End(Dwc2Pipe pipe, uint happened)
        {
            var wasFirstHalf = IsInHalves(pipe) && !pipe.IsSecondHalf;
            var moved = Take(pipe, happened);
            Free(pipe);
            if ((happened & (Registers.Finished | Registers.Stalled)) == Registers.Finished)
            {
                Advance(pipe, moved);
            }
            else if ((happened & Registers.Stalled) != 0)
            {
                Fail(pipe, isStall: true);
            }
            else if ((happened & Registers.Babble) != 0)
            {
                Fail(pipe, isStall: false);
            }
            else if (pipe.IsInterrupt && (happened & (Registers.TransactionError | Registers.BusError | Registers.ToggleError)) == Registers.ToggleError)
            {
                // It was thrown away, since the one before it never came here: the hub had it when IsTheFrame was too late. The next is right again.
                NextTime(pipe);
            }
            else if ((happened & (Registers.TransactionError | Registers.BusError | Registers.ToggleError)) != 0)
            {
                // It answered since the last error, or not.
                Repeat(pipe, isNew: moved != 0 || (happened & (Registers.Nak | Registers.Ack | Registers.NotYet)) != 0);
            }
            else if ((happened & Registers.FrameOverrun) != 0)
            {
                pipe.IsSecondHalf = false;
                pipe.DueAt = _host.Milliseconds + 1;
            }
            else if ((happened & Registers.NotYet) != 0)
            {
                // The hub does not know yet. An interrupt endpoint is seen to by IsTheFrame.
                if (!pipe.IsSecondHalf)
                    pipe.NeedsPing = true;
                else if (!pipe.IsInterrupt && (_controller.Frame - pipe.StartedIn & Registers.FrameMask) > SecondHalfTries)
                    Repeat(pipe, isNew: false);
            }
            else if ((happened & Registers.Nak) != 0)
            {
                pipe.Errors = 0;
                pipe.IsSecondHalf = false;
                if (pipe.IsInterrupt)
                    NextTime(pipe);
                else if (++pipe.Naks > MostQuickNaks)
                    pipe.DueAt = _host.Milliseconds + 1;
            }
            else if ((happened & Registers.Ack) != 0 && wasFirstHalf)
            {
                pipe.IsSecondHalf = true;
            }
            else if (pipe.IsInterrupt)
            {
                // There was no room for it in the frame.
                pipe.IsSecondHalf = false;
                pipe.DueAt = _host.Milliseconds + 1;
            }
            else
            {
                Repeat(pipe, isNew: moved != 0);
            }
        }

        // Counts what went through, and gives how many bytes that is. The controller's own count of what it sent is not to be relied on after an error.
        private int Take(Dwc2Pipe pipe, uint happened)
        {
            var channel = pipe.Channel;
            var size = Read(channel, Registers.Size);
            Write(channel, Registers.Happened, Registers.AllHappened);
            if (pipe.Stage != Stage.Data || pipe.Active.Count == 0)
                return 0;
            var isFinished = (happened & Registers.Finished) != 0;
            // The first half says nothing of the device.
            if (IsInHalves(pipe) && !(isFinished && pipe.IsSecondHalf))
                return 0;
            var packets = pipe.Packets - (int)(size >> Registers.PacketsShift & Registers.PacketsMask);
            packets = packets < 0 ? 0 : packets;
            int moved;
            if (pipe.Active[0].IsIn)
            {
                var left = (int)(size & Registers.BytesMask);
                moved = left < pipe.Bytes ? pipe.Bytes - left : 0;
                // A packet that is not full ends it, also an empty one.
                if (isFinished)
                    packets = moved / pipe.PacketBytes + (moved < pipe.Bytes ? 1 : 0);
            }
            else
            {
                packets = isFinished ? pipe.Packets : packets;
                moved = packets * pipe.PacketBytes;
                moved = isFinished || moved > pipe.Bytes ? pipe.Bytes : moved;
            }

            pipe.IsOdd ^= (packets & 1) != 0;
            pipe.Done += moved;
            return moved;
        }

        // What the channel was given is through.
        private void Advance(Dwc2Pipe pipe, int moved)
        {
            var transfer = pipe.Active[0];
            pipe.Errors = pipe.Naks = 0;
            pipe.IsSecondHalf = false;
            switch (pipe.Stage)
            {
                case Stage.Setup:
                    pipe.Stage = transfer.Bytes != 0 ? Stage.Data : Stage.Status;
                    pipe.IsOdd = true;
                    return;
                case Stage.Data:
                    if (pipe.Done > transfer.Bytes)
                    {
                        // More than it was asked for, though there was room.
                        Fail(pipe, isStall: false);
                        return;
                    }

                    if (pipe.Done < transfer.Bytes && !(transfer.IsIn && moved < pipe.Bytes))
                        return;
                    if (transfer.IsRequest)
                    {
                        pipe.Stage = Stage.Status;
                        return;
                    }

                    break;
            }

            transfer.Moved = pipe.Done;
            Release(pipe);
            Devices.Transfers.Complete(pipe, transfer);
        }

        /// <param name="isNew">The last error is over.</param>
        private void Repeat(Dwc2Pipe pipe, bool isNew)
        {
            pipe.Errors = isNew ? 1 : pipe.Errors + 1;
            pipe.IsSecondHalf = false;
            if (pipe.Errors >= MostErrors)
                Fail(pipe, isStall: false);
            else if (pipe.IsInterrupt)
                NextTime(pipe);
            else
                pipe.NeedsPing = pipe.Device.Speed == UsbSpeed.High;
        }

        private void Fail(Dwc2Pipe pipe, bool isStall)
        {
            Release(pipe);
            Devices.Transfers.Fail(pipe, isStall);
        }

        private void NextTime(Dwc2Pipe pipe)
        {
            var milliseconds = (1u << pipe.Endpoint!.Interval) / 8;
            pipe.DueAt = _host.Milliseconds + (milliseconds == 0 ? 1 : milliseconds);
            pipe.IsSecondHalf = pipe.WaitsForFrame = false;
        }

        private void Free(Dwc2Pipe pipe)
        {
            if (pipe.Channel >= 0)
                _channels[pipe.Channel] = null;
            pipe.Channel = -1;
        }

        private void Release(Dwc2Pipe pipe)
        {
            Free(pipe);
            _busy.Remove(pipe);
        }

        private bool IsOver(int channel, int milliseconds) =>
            _controller.Poll(() => (Read(channel, Registers.Happened) & Registers.Halted) != 0 || (Read(channel, Registers.Character) & Registers.Enable) == 0, milliseconds);

        private uint Read(int channel, ulong register) => _registers.Read32(Registers.Channels + (ulong)channel * Registers.ChannelStride + register);

        private void Write(int channel, ulong register, uint value) => _registers.Write32(Registers.Channels + (ulong)channel * Registers.ChannelStride + register, value);
    }
}
