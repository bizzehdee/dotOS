#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Drivers.Block;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>
    /// The server's side of one interface (#82): it checks what the driver asks, and hands it to the controller's worker, which says when it
    /// has ended. The calls come on another thread than <see cref="Ended"/>, <see cref="HubEnded"/> and <see cref="Remove"/>.
    /// </summary>
    internal sealed class UsbSession : IUsbInterface
    {
        private const byte HubClass = 9;

        private readonly IUsbBus _bus;
        private readonly bool _isOnly;
        private readonly Gate _gate = new Gate();
        private readonly Queue<UsbTransfer> _ended = new Queue<UsbTransfer>();
        private Notification _changed;
        private ulong _bits;
        private ulong _generation;                              // 0 until it is opened
        private ulong _last;
        private int _count;
        private volatile bool _isGone;
        private bool _isHubBusy;
        private bool _hasHubResult;
        private Status _hubResult;

        public UsbSession(IUsbBus bus, UsbDevice device, UsbInterface own, bool isOnly)
        {
            _bus = bus;
            Device = device;
            Interface = own;
            _isOnly = isOnly;
        }

        public UsbDevice Device { get; }

        public UsbInterface Interface { get; }

        /// <summary>What it was reported as; 0 when it was not. The worker's.</summary>
        public ulong Child { get; set; }

        public Status Open(Notification changed, ulong bits, out UsbSpeed speed, out uint depth, out uint descriptorBytes)
        {
            speed = Device.Speed;
            depth = (uint)Device.Depth;
            descriptorBytes = (uint)Interface.Descriptors.Length;
            _gate.Enter();
            var before = _isGone ? changed : _changed;
            var isGone = _isGone;
            if (!isGone)
            {
                _changed = changed;
                _bits = bits;
                _generation++;
                _count = 0;
                _isHubBusy = _hasHubResult = false;
                Empty();
                // In the queue before anything that this client asks for.
                _bus.Post(() => _bus.Restart(this));
            }

            _gate.Exit();
            if (before.IsValid)
                before.Close();
            return isGone ? Status.DeviceRemoved : Status.Ok;
        }

        public Status ReadDescriptors(uint offset, out byte[] part)
        {
            var all = Interface.Descriptors;
            var left = offset < (uint)all.Length ? all.Length - (int)offset : 0;
            part = left == 0 ? new byte[0] : all.AsSpan((int)offset, left < IUsbInterface.MaxDescriptorBytes ? left : IUsbInterface.MaxDescriptorBytes).ToArray();
            return _isGone ? Status.DeviceRemoved : Status.Ok;
        }

        public Status Transfer(byte endpoint, uint bytes, MemoryObject buffer, out ulong transfer)
        {
            transfer = 0;
            var isIn = (endpoint & 0x80) != 0;
            var pages = Take(buffer, out var status);
            if (status == Status.Ok && (pages == null || !HasEndpoint(endpoint) || bytes > IUsbInterface.MaxTransferBytes || bytes > (uint)pages.Length || (bytes == 0 && isIn)))
                status = Status.InvalidArgument;
            return Submit(status, endpoint, pages, (id, generation) => UsbTransfer.OfClient(this, id, generation, isIn, (int)bytes, pages), out transfer);
        }

        public Status Request(ulong setup, MemoryObject buffer, out ulong transfer)
        {
            var pages = Take(buffer, out var status);
            if (status == Status.Ok && UsbRequest.Bytes(setup) > (pages?.Length ?? 0))
                status = Status.InvalidArgument;
            if (status == Status.Ok && !UsbRequest.IsAllowed(setup, Interface, _isOnly))
                status = Status.MissingRights;
            return Submit(status, 0, pages, (id, generation) => UsbTransfer.Request(this, id, generation, setup, pages), out transfer);
        }

        public Status NextEnded(out ulong transfer, out Status result, out uint moved, out MemoryObject buffer)
        {
            transfer = 0;
            moved = 0;
            result = Status.Ok;
            buffer = default;
            _gate.Enter();
            var status = _isGone ? Status.DeviceRemoved : _ended.Count == 0 ? Status.WouldBlock : Status.Ok;
            var next = status == Status.Ok ? _ended.Dequeue() : null;
            if (next != null)
                _count--;
            _gate.Exit();
            if (next == null)
                return status;
            transfer = next.Id;
            result = next.Result;
            moved = (uint)next.Moved;
            if (next.Buffer == null)
                return Status.Ok;
            buffer = next.Buffer.Detach();
            // When the reply cannot move it to the caller it goes, instead of filling this process's table.
            IpcServer.ReleaseAfterReply(buffer.Handle);
            return Status.Ok;
        }

        public Status GiveUp(byte endpoint) => Act(endpoint, () => _bus.GiveUp(this, endpoint));

        public Status ClearHalt(byte endpoint) => endpoint == 0 ? Status.InvalidArgument : Act(endpoint, () => _bus.ClearHalt(this, endpoint));

        public Status SetHub(uint ports, uint thinkTime) => Ask(client => _bus.SetHub(this, client, ports, thinkTime));

        public Status ReserveAddress(uint port) => Ask(client => _bus.ReserveAddress(this, client, port));

        public Status AttachPort(uint port, UsbSpeed speed) => Ask(client => _bus.AttachPort(this, client, port, speed));

        public Status DetachPort(uint port) => Ask(client => _bus.DetachPort(this, client, port));

        public Status HubResult(out Status result)
        {
            _gate.Enter();
            var status = _isGone ? Status.DeviceRemoved : _hasHubResult ? Status.Ok : Status.WouldBlock;
            result = _hubResult;
            _hasHubResult = false;
            _gate.Exit();
            return status;
        }

        /// <summary>The worker: the transfer is the client's again, if it still is that client.</summary>
        public void Ended(UsbTransfer transfer)
        {
            _gate.Enter();
            var isWanted = !_isGone && transfer.Generation == _generation;
            if (isWanted)
            {
                _ended.Enqueue(transfer);
                _changed.Signal(_bits);
            }

            _gate.Exit();
            if (!isWanted)
                transfer.Buffer?.Close();
        }

        /// <summary>The worker: what a hub's driver asked for is done, if it is still the same driver.</summary>
        public void HubEnded(ulong client, Status result)
        {
            _gate.Enter();
            if (!_isGone && client == _generation)
            {
                _isHubBusy = false;
                _hasHubResult = true;
                _hubResult = result;
                _changed.Signal(_bits);
            }

            _gate.Exit();
        }

        /// <summary>The worker: the device is gone, or is not looked after any more. From now on every call says so.</summary>
        public void Remove()
        {
            _gate.Enter();
            var changed = _changed;
            _isGone = true;
            _changed = default;
            Empty();
            _gate.Exit();
            if (!changed.IsValid)
                return;
            changed.Signal(_bits);
            changed.Close();
        }

        private bool HasEndpoint(byte address) => Interface.Endpoints.Exists(each => each.Address == address);

        private static PageBuffer? Take(MemoryObject buffer, out Status status)
        {
            status = Status.Ok;
            var pages = buffer.IsValid ? PageBuffer.Open(buffer, out status) : null;
            if (pages == null && buffer.IsValid)
                buffer.Close();
            return pages;
        }

        private Status Submit(Status status, byte endpoint, PageBuffer? pages, Func<ulong, ulong, UsbTransfer> make, out ulong transfer)
        {
            transfer = 0;
            _gate.Enter();
            if (_isGone)
                status = Status.DeviceRemoved;
            else if (_generation == 0)
                status = Status.InvalidArgument;
            else if (status == Status.Ok && _count == IUsbInterface.MaxTransfers)
                status = Status.WouldBlock;
            if (status == Status.Ok)
            {
                _count++;
                transfer = ++_last;
                var made = make(transfer, _generation);
                _bus.Post(() => _bus.Submit(this, endpoint, made));
            }

            _gate.Exit();
            if (status != Status.Ok)
                pages?.Close();
            return status;
        }

        private Status Act(byte endpoint, Action what)
        {
            if (endpoint != 0 && !HasEndpoint(endpoint))
                return Status.InvalidArgument;
            _gate.Enter();
            var status = _isGone ? Status.DeviceRemoved : _generation == 0 ? Status.InvalidArgument : Status.Ok;
            if (status == Status.Ok)
                _bus.Post(what);
            _gate.Exit();
            return status;
        }

        private Status Ask(Action<ulong> what)
        {
            if (Interface.Class != HubClass || !_isOnly)
                return Status.MissingRights;
            _gate.Enter();
            var status = _isGone ? Status.DeviceRemoved : _generation == 0 ? Status.InvalidArgument : _isHubBusy ? Status.WouldBlock : Status.Ok;
            if (status == Status.Ok)
            {
                _isHubBusy = true;
                _hasHubResult = false;
                var client = _generation;
                _bus.Post(() => what(client));
            }

            _gate.Exit();
            return status;
        }

        // Under the gate.
        private void Empty()
        {
            while (_ended.TryDequeue(out var each))
                each.Buffer?.Close();
        }
    }
}
