#nullable enable
using System;
using System.Threading;
using DotOS.Abi;
using DotOS.Drivers.Usb.Host;
using DotOS.Interfaces;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>
    /// What an xHCI controller does for its devices (#82; xHCI 1.2c §4.3 to §4.11): it knows each by a slot with a context, and each pipe by a ring.
    /// </summary>
    internal sealed class XhciSlots : IUsbController
    {
        private const uint HubBit = 1 << 26;
        private const uint MostRoutePort = 15;

        private const uint OnShort = 1 << 2;
        private const uint Chain = 1 << 4;
        private const uint OnEnd = 1 << 5;
        private const uint Immediate = 1 << 6;
        private const uint In = 1 << 16;
        private const int LengthShift = 17;                     // of how many packets follow
        private const int MostFollowing = 31;

        private readonly XhciController _controller;
        private readonly DmaPages _pages;
        private readonly DmaBuffer _contexts;                   // the addresses of the devices' contexts, by slot
        private readonly DmaBuffer _input;
        private readonly int _contextBytes;
        private readonly UsbSleep _sleep;

        /// <param name="slots">How many are used, numbered from 1.</param>
        public XhciSlots(XhciController controller, IUsbHost host, DmaPages pages, DmaBuffer contexts, DmaBuffer input, int contextBytes, int slots)
        {
            _controller = controller;
            _pages = pages;
            _contexts = contexts;
            _input = input;
            _contextBytes = contextBytes;
            Devices = new UsbDevices(this, host, pages, slots);
            _sleep = new UsbSleep(controller, host, Devices.Transfers);
        }

        public UsbDevices Devices { get; }

        public bool IsBroken
        {
            get => _controller.IsBroken;
            set => _controller.IsBroken = value;
        }

        public void Post(Action what) => _controller.Post(what);

        public void Later(Action what) => _controller.Later(what);

        public Status WaitFor(Func<bool> isDone) => _controller.WaitFor(isDone);

        public void LookAtPostponed() => _controller.LookAtPostponed();

        public void Use(UsbDevice device) => _sleep.Use(device);

        public bool Wake(UsbDevice device) => _sleep.Wake(device);

        public void LookForIdle(UsbDevice device) => _sleep.Look(device);

        public Status Enter(UsbDevice device)
        {
            var status = _controller.Command(0, Trb.ControlOf(TrbType.EnableSlot) | device.Root.SlotType << 16);
            if (status != Status.Ok)
                return status;
            var slot = _controller.Answer.Slot;
            if (device.Pages.Count == 0)
            {
                var context = _pages.Take();
                var ring = _pages.Take();
                if (context == null || ring == null)
                {
                    if (context != null)
                        _pages.Give(context);
                    _controller.Command(0, Trb.ControlOf(TrbType.DisableSlot) | slot << 24);
                    return Status.QuotaExceeded;
                }

                device.Pages.Add(context);
                device.Pages.Add(ring);
                device.Pipes[UsbPipe.DefaultIndex] = new XhciPipe(slot, null, new ProducerRing(ring));
            }

            // One that comes back after the machine slept (#109) has old entries in its rings.
            foreach (var pipe in device.Pipes)
                (pipe as XhciPipe)?.Ring.Reset();
            ContextOf(device).Span.Clear();
            ContextOf(device).SyncForDevice();
            device.Slot = slot;
            return Status.Ok;
        }

        public Status Address(UsbDevice device)
        {
            _contexts.Write64((int)device.Slot * 8, ContextOf(device).PhysicalAddress);
            _contexts.SyncForDevice((int)device.Slot * 8, 8);
            BeginInput(1 | 1 << UsbPipe.DefaultIndex, 0);
            WriteSlot(device, isNew: true);
            WriteDefaultEndpoint(device);
            _input.SyncForDevice();
            var status = _controller.Command(_input.PhysicalAddress, Trb.ControlOf(TrbType.AddressDevice) | device.Slot << 24);
            if (status == Status.Ok)
                _controller.Recover();
            return status;
        }

        public uint AddressOf(UsbDevice device)
        {
            ContextOf(device).SyncForCpu(0, 16);
            return ContextOf(device).Read32(12) & 0x7F;
        }

        public Status UpdateDefault(UsbDevice device)
        {
            BeginInput(1 << UsbPipe.DefaultIndex, 0);
            WriteDefaultEndpoint(device);
            _input.SyncForDevice();
            return _controller.Command(_input.PhysicalAddress, Trb.ControlOf(TrbType.EvaluateContext) | device.Slot << 24);
        }

        public UsbPipe? Open(UsbDevice device, UsbEndpoint endpoint)
        {
            var ring = _pages.Take();
            if (ring == null)
                return null;
            device.Pages.Add(ring);
            return new XhciPipe(device.Slot, endpoint, new ProducerRing(ring));
        }

        public Status Configure(UsbDevice device)
        {
            var add = 1u;
            foreach (var pipe in device.Pipes)
                add |= pipe?.Endpoint != null ? 1u << pipe.Index : 0;
            if (add == 1)
                return Status.Ok;
            BeginInput(add, 0);
            foreach (var pipe in device.Pipes)
            {
                if (pipe?.Endpoint != null)
                    WriteEndpoint((XhciPipe)pipe);
            }

            return SendConfiguration(device);
        }

        public Status SetHub(UsbDevice device)
        {
            BeginInput(1, 0);
            return SendConfiguration(device);
        }

        public bool Leave(UsbDevice device)
        {
            // The slot must not be taken from a device while a transfer is under way (§4.6.4). When it is not any more, stopping fails, and that is fine.
            foreach (var pipe in device.Pipes)
            {
                if (pipe != null && pipe.Active.Count != 0 && !IsBroken)
                    _controller.Command(0, Trb.ControlOf(TrbType.StopEndpoint) | Target(pipe));
            }

            if (IsBroken)
                return false;
            if (_controller.Command(0, Trb.ControlOf(TrbType.DisableSlot) | device.Slot << 24) != Status.Ok && _controller.Answer.Code != CompletionCode.SlotNotEnabled)
            {
                IsBroken = true;
                return false;
            }

            _contexts.Write64((int)device.Slot * 8, 0);
            _contexts.SyncForDevice((int)device.Slot * 8, 8);
            return true;
        }

        public void Forget()
        {
            _contexts.Span.Slice(8).Clear();
            _contexts.SyncForDevice();
        }

        // §4.6.8 to §4.6.10.
        public bool Halt(UsbPipe pipe)
        {
            // One that has stopped by now refuses, and that is fine.
            if (!pipe.IsHalted)
                _controller.Command(0, Trb.ControlOf(TrbType.StopEndpoint) | Target(pipe));
            // Also when that came to light only now.
            if (pipe.IsHalted && !IsBroken)
                _controller.Command(0, Trb.ControlOf(TrbType.ResetEndpoint) | Target(pipe));
            return !IsBroken;
        }

        public Status Continue(UsbPipe pipe, bool isAfresh)
        {
            var ring = ((XhciPipe)pipe).Ring;
            ring.Reset();
            if (!isAfresh)
                return _controller.Command(ring.Address | Trb.CycleBit, Trb.ControlOf(TrbType.SetDequeuePointer) | Target(pipe));
            // Taking the endpoint out and in again has it count packets from the start, also when it was not halted (§4.6.6).
            BeginInput(1 | 1u << pipe.Index, 1u << pipe.Index);
            WriteEndpoint((XhciPipe)pipe);
            return SendConfiguration(Devices.Find(pipe.Slot)!);
        }

        public bool HasRoom(UsbPipe pipe, UsbTransfer next)
        {
            var used = 0;
            foreach (var each in pipe.Active)
                used += EntriesOf(each);
            return used + EntriesOf(next) <= ProducerRing.MostWaiting;
        }

        public void Start(UsbPipe pipe)
        {
            Interlocked.MemoryBarrier();                        // the entries before the doorbell
            _controller.Ring(pipe.Slot, (uint)pipe.Index);
        }

        /// <summary>What the controller says of an entry in a pipe's ring.</summary>
        public void Take(in Trb found)
        {
            // One of a device that was given up may still come. Whoever stopped a pipe ends what was going on.
            if (Devices.Find(found.Slot)?.Pipes[found.Endpoint] is not { } pipe
                || found.Code is CompletionCode.Stopped or CompletionCode.StoppedInvalidLength or CompletionCode.StoppedShortPacket)
                return;
            UsbTransfer? transfer = null;
            var entry = 0UL;
            foreach (var each in pipe.Active)
            {
                entry = (found.Parameter - each.First) / Trb.Bytes;
                if (found.Parameter < each.First || entry >= (ulong)EntriesOf(each))
                    continue;
                transfer = each;
                break;
            }

            // Whatever else it is, the controller goes no further here.
            if (found.Code is not (CompletionCode.Success or CompletionCode.ShortPacket))
                Devices.Transfers.Fail(pipe, found.Code == CompletionCode.Stall);
            // A short transfer can be announced twice, and one that was given up can still end.
            else if (transfer != null)
                Progress(pipe, transfer, (int)entry, found);
        }

        public void Put(UsbPipe pipe, UsbTransfer transfer)
        {
            var ring = ((XhciPipe)pipe).Ring;
            transfer.First = ring.Begin(EntriesOf(transfer));
            var direction = transfer.IsIn ? In : 0;
            if (transfer.IsRequest)
            {
                var kind = transfer.Bytes == 0 ? 0u : transfer.IsIn ? 3u : 2u;
                ring.Put(transfer.Setup, 8, Trb.ControlOf(TrbType.SetupStage) | Immediate | kind << 16);
            }

            var packet = pipe.PacketBytes;
            var count = transfer.PagesNeeded;
            for (var i = 0; i < count; i++)
            {
                var isLast = i == count - 1;
                var control = Trb.ControlOf(TrbType.Normal);
                if (transfer.IsRequest && i == 0)
                    control = Trb.ControlOf(TrbType.DataStage) | direction;
                control |= (transfer.IsIn ? OnShort : 0) | (isLast ? transfer.IsRequest ? 0 : OnEnd : Chain);
                // How many packets are still to come after this entry (§4.10.2.4).
                var done = (i + 1) * DmaPages.PageBytes;
                var following = isLast ? 0 : (transfer.Bytes + packet - 1) / packet - done / packet;
                ring.Put(transfer.Pages[i].PhysicalAddress, (uint)UsbTransfers.PartBytes(transfer, i) | (uint)(following < MostFollowing ? following : MostFollowing) << LengthShift, control);
            }

            // The status goes the other way.
            if (transfer.IsRequest)
                ring.Put(0, 0, Trb.ControlOf(TrbType.StatusStage) | OnEnd | (transfer.IsIn && transfer.Bytes != 0 ? 0 : In));
            ring.End();
        }

        private void Progress(UsbPipe pipe, UsbTransfer transfer, int entry, in Trb found)
        {
            var page = transfer.IsRequest ? entry - 1 : entry;
            if (page >= 0 && page < transfer.PagesNeeded)
            {
                var part = UsbTransfers.PartBytes(transfer, page);
                transfer.Moved = page * DmaPages.PageBytes + (found.Left < (uint)part ? part - (int)found.Left : 0);
                // The end of a request is still to come.
                if (transfer.IsRequest)
                {
                    transfer.IsShort = true;
                    return;
                }
            }
            else if (!transfer.IsRequest || entry != EntriesOf(transfer) - 1)
            {
                return;
            }
            else if (!transfer.IsShort)
            {
                transfer.Moved = transfer.Bytes;
            }

            Devices.Transfers.Complete(pipe, transfer);
        }

        private static int EntriesOf(UsbTransfer transfer) => transfer.PagesNeeded + (transfer.IsRequest ? 2 : 0);

        private static uint Target(UsbPipe pipe) => pipe.Slot << 24 | (uint)pipe.Index << 16;

        private static DmaBuffer ContextOf(UsbDevice device) => device.Pages[0];

        // What BeginInput began.
        private Status SendConfiguration(UsbDevice device)
        {
            WriteSlot(device);
            _input.SyncForDevice();
            return _controller.Command(_input.PhysicalAddress, Trb.ControlOf(TrbType.ConfigureEndpoint) | device.Slot << 24);
        }

        private void BeginInput(uint add, uint drop)
        {
            _input.Span.Clear();
            _input.Write32(0, drop);
            _input.Write32(4, add);
        }

        // What every command that takes a slot context has in it (§6.2.2). With `isNew`, the controller is to know no more than the default pipe yet.
        private void WriteSlot(UsbDevice device, bool isNew = false)
        {
            var at = _contextBytes;
            var ports = isNew ? 0 : device.HubPorts;
            var last = UsbPipe.DefaultIndex;
            for (var i = 0; i < device.Pipes.Length && !isNew; i++)
                last = device.Pipes[i] == null ? last : i;
            _input.Write32(at, RouteTo(device) | (uint)device.Speed << 20 | (ports != 0 ? HubBit : 0) | (uint)last << 27);
            _input.Write32(at + 4, (uint)device.Root.Number << 16 | ports << 24);
            _input.Write32(at + 8, (device.Translator?.Slot ?? 0) | device.TranslatorPort << 8 | (device.Speed == UsbSpeed.High ? device.ThinkTime : 0) << 16);
        }

        // §8.9.
        private static uint RouteTo(UsbDevice device) =>
            device.Hub == null ? 0 : RouteTo(device.Hub) | (device.Port < MostRoutePort ? device.Port : MostRoutePort) << 4 * device.Hub.Depth;

        private void WriteDefaultEndpoint(UsbDevice device)
        {
            var pipe = (XhciPipe)device.Pipes[UsbPipe.DefaultIndex]!;
            var at = 2 * _contextBytes;
            _input.Write32(at + 4, 3 << 1 | 4 << 3 | (uint)pipe.PacketBytes << 16);     // three tries, a control endpoint
            _input.Write64(at + 8, pipe.Ring.Address | Trb.CycleBit);
            _input.Write32(at + 16, 8);                         // what its transfers have on average
        }

        // §6.2.3, for a ring that is empty.
        private void WriteEndpoint(XhciPipe pipe)
        {
            var endpoint = pipe.Endpoint!;
            var at = (1 + pipe.Index) * _contextBytes;
            var type = (endpoint.IsInterrupt ? 3u : 2u) | (endpoint.IsIn ? 4u : 0);
            var most = endpoint.IsInterrupt ? (uint)(endpoint.PacketBytes * (endpoint.Burst + 1)) : 0;
            _input.Write32(at, (uint)endpoint.Interval << 16 | most >> 16 << 24);
            _input.Write32(at + 4, 3 << 1 | type << 3 | (uint)endpoint.Burst << 8 | (uint)endpoint.PacketBytes << 16);
            _input.Write64(at + 8, pipe.Ring.Address | Trb.CycleBit);
            _input.Write32(at + 16, (endpoint.IsInterrupt ? 1024u : 3072u) | (most & 0xFFFF) << 16);
        }
    }
}
