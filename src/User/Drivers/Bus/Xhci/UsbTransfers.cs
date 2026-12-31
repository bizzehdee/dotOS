#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>
    /// Puts transfers into the rings and takes them out again (#82; xHCI 1.2c §4.11.2). It gives the controller no commands: what needs one is
    /// left in <see cref="UsbPipe.IsRecovering"/>, for the worker to do when it is not in the middle of something else.
    /// </summary>
    internal sealed class UsbTransfers
    {
        private const uint OnShort = 1 << 2;
        private const uint Chain = 1 << 4;
        private const uint OnEnd = 1 << 5;
        private const uint Immediate = 1 << 6;
        private const uint In = 1 << 16;
        private const int LengthShift = 17;                     // of how many packets follow
        private const int MostFollowing = 31;

        private readonly DmaPages _pages;
        private readonly Action<uint, uint> _ring;
        private readonly Action<UsbPipe> _recover;

        /// <param name="ring">Rings a slot's doorbell for an endpoint.</param>
        /// <param name="recover">Has <see cref="UsbPipe.IsRecovering"/> seen to.</param>
        public UsbTransfers(DmaPages pages, Action<uint, uint> ring, Action<UsbPipe> recover)
        {
            _pages = pages;
            _ring = ring;
            _recover = recover;
        }

        public void Submit(UsbPipe pipe, UsbTransfer transfer)
        {
            if (pipe.IsGone || pipe.Refusal != Status.Ok)
            {
                End(transfer, pipe.IsGone ? Status.DeviceRemoved : pipe.Refusal);
                return;
            }

            pipe.WasUsed = true;
            pipe.Waiting.Add(transfer);
            Start(pipe);
        }

        /// <summary>As many as the ring takes: requests go one after the other.</summary>
        public void Start(UsbPipe pipe)
        {
            var isAny = false;
            while (!pipe.IsRecovering && !pipe.IsAsleep && !pipe.IsGone && pipe.Waiting.Count != 0)
            {
                var at = pipe.IsForBus ? pipe.Waiting.FindIndex(each => each.Session == null) : 0;
                if (at < 0)
                    break;
                var next = pipe.Waiting[at];
                var used = 0;
                foreach (var each in pipe.Active)
                    used += each.Entries;
                if (pipe.Endpoint == null ? pipe.Active.Count != 0 : used + next.Entries > ProducerRing.MostWaiting)
                    break;
                pipe.Waiting.RemoveAt(at);
                var status = Prepare(next);
                if (status != Status.Ok)
                {
                    End(next, status);
                    continue;
                }

                Put(pipe, next);
                pipe.Active.Add(next);
                isAny = true;
            }

            if (!isAny)
                return;
            Interlocked.MemoryBarrier();                        // the entries before the doorbell
            _ring(pipe.Slot, (uint)pipe.Index);
        }

        /// <summary>What the controller says of an entry in the pipe's ring.</summary>
        public void Take(UsbPipe pipe, in Trb found)
        {
            // Whoever stopped it ends what was going on.
            if (found.Code is CompletionCode.Stopped or CompletionCode.StoppedInvalidLength or CompletionCode.StoppedShortPacket)
                return;
            UsbTransfer? transfer = null;
            var entry = 0UL;
            foreach (var each in pipe.Active)
            {
                entry = (found.Parameter - each.First) / Trb.Bytes;
                if (found.Parameter < each.First || entry >= (ulong)each.Entries)
                    continue;
                transfer = each;
                break;
            }

            if (found.Code is CompletionCode.Success or CompletionCode.ShortPacket)
            {
                // A short transfer can be announced twice, and one that was given up can still end.
                if (transfer != null)
                    Progress(pipe, transfer, (int)entry, found);
                return;
            }

            // Whatever else it is, the controller goes no further here.
            if (pipe.IsHalted || pipe.Active.Count == 0)
                return;
            pipe.IsHalted = true;
            var status = found.Code == CompletionCode.Stall ? Status.DeviceError : Status.TimedOut;
            EndActive(pipe, status);
            if (pipe.Endpoint == null)
            {
                Recover(pipe);
            }
            else if (!pipe.IsClearing && !pipe.IsRestarting)
            {
                // Otherwise the remedy is on its way already, and what waits comes after that.
                pipe.Refusal = status;
                EndWaiting(pipe, status);
            }
        }

        /// <summary>Gives up what <paramref name="session"/> has in the pipe; null for the driver's own.</summary>
        public void GiveUp(UsbPipe pipe, UsbSession? session)
        {
            for (var i = pipe.Waiting.Count - 1; i >= 0; i--)
            {
                var each = pipe.Waiting[i];
                if (each.Session != session)
                    continue;
                pipe.Waiting.RemoveAt(i);
                End(each, Status.TimedOut);
            }

            if (!pipe.IsGone && pipe.Active.Exists(each => each.Session == session))
                Recover(pipe);
        }

        /// <summary>Has both sides start afresh. What was still to come is given up; what is handed in after this waits.</summary>
        public void ClearHalt(UsbPipe pipe)
        {
            if (pipe.IsGone)
                return;
            EndWaiting(pipe, Status.TimedOut);
            pipe.Refusal = Status.Ok;
            pipe.IsClearing = true;
            Recover(pipe);
        }

        /// <summary>
        /// For a new driver: what the last one began is given up. While it works neither side starts afresh, as the device might refuse to,
        /// and then they no longer agree on the next packet (#177).
        /// </summary>
        public void Restart(UsbPipe pipe)
        {
            if (pipe.IsGone || !pipe.WasUsed)
                return;
            if (pipe.IsHalted || pipe.Refusal != Status.Ok)
            {
                ClearHalt(pipe);
                return;
            }

            EndWaiting(pipe, Status.TimedOut);
            pipe.IsRestarting = true;
            Recover(pipe);
        }

        /// <summary>
        /// The controller has forgotten the pipe (#109). What was in its ring is done from the start once the device is back, unless it was to end anyway: the
        /// device has forgotten it too.
        /// </summary>
        public void Lose(UsbPipe pipe)
        {
            if (pipe.IsRecovering)
                EndActive(pipe, Status.TimedOut);
            for (var i = pipe.Active.Count - 1; i >= 0; i--)
            {
                var each = pipe.Active[i];
                foreach (var page in each.Pages)
                    _pages.Give(page);
                each.Pages.Clear();
                each.Moved = 0;
                each.IsShort = false;
                pipe.Waiting.Insert(0, each);
            }

            pipe.Active.Clear();
            pipe.Ring.Reset();
            pipe.IsHalted = false;
            pipe.IsAsleep = true;
            pipe.IsForBus = false;
            pipe.Slot = 0;
        }

        /// <summary>The controller does nothing with the ring any more.</summary>
        public void EndActive(UsbPipe pipe, Status status)
        {
            while (pipe.Active.Count != 0)
            {
                var first = pipe.Active[0];
                pipe.Active.RemoveAt(0);
                first.Moved = 0;
                End(first, status);
            }
        }

        public void EndWaiting(UsbPipe pipe, Status status)
        {
            while (pipe.Waiting.Count != 0)
            {
                var first = pipe.Waiting[0];
                pipe.Waiting.RemoveAt(0);
                End(first, status);
            }
        }

        private void Recover(UsbPipe pipe)
        {
            if (pipe.IsRecovering)
                return;
            pipe.IsRecovering = true;
            _recover(pipe);
        }

        private Status Prepare(UsbTransfer transfer)
        {
            for (var i = 0; i < transfer.PagesNeeded; i++)
            {
                var page = _pages.Take();
                if (page == null)
                    return Status.QuotaExceeded;
                transfer.Pages.Add(page);
                // What another device moved is not this one's to see, and not what a short answer leaves either.
                page.Span.Clear();
                var status = transfer.IsIn ? Status.Ok : transfer.Copy(i, PartBytes(transfer, i), toDevice: true);
                if (status != Status.Ok)
                    return status;
                page.SyncForDevice();
            }

            return Status.Ok;
        }

        private static int PartBytes(UsbTransfer transfer, int page)
        {
            var left = transfer.Bytes - page * DmaPages.PageBytes;
            return left < DmaPages.PageBytes ? left : DmaPages.PageBytes;
        }

        private static void Put(UsbPipe pipe, UsbTransfer transfer)
        {
            var ring = pipe.Ring;
            transfer.First = ring.Begin(transfer.Entries);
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
                ring.Put(transfer.Pages[i].PhysicalAddress, (uint)PartBytes(transfer, i) | (uint)(following < MostFollowing ? following : MostFollowing) << LengthShift, control);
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
                var part = PartBytes(transfer, page);
                transfer.Moved = page * DmaPages.PageBytes + (found.Left < (uint)part ? part - (int)found.Left : 0);
                // The end of a request is still to come.
                if (transfer.IsRequest)
                {
                    transfer.IsShort = true;
                    return;
                }
            }
            else if (!transfer.IsRequest || entry != transfer.Entries - 1)
            {
                return;
            }
            else if (!transfer.IsShort)
            {
                transfer.Moved = transfer.Bytes;
            }

            pipe.Active.Remove(transfer);
            End(transfer, Status.Ok);
            Start(pipe);
        }

        private void End(UsbTransfer transfer, Status status)
        {
            for (var i = 0; status == Status.Ok && transfer.IsIn && i * DmaPages.PageBytes < transfer.Moved; i++)
            {
                var left = transfer.Moved - i * DmaPages.PageBytes;
                var part = left < DmaPages.PageBytes ? left : DmaPages.PageBytes;
                transfer.Pages[i].SyncForCpu(0, part);
                status = transfer.Copy(i, part, toDevice: false);
            }

            foreach (var page in transfer.Pages)
                _pages.Give(page);
            transfer.Pages.Clear();
            transfer.Result = status;
            transfer.HasEnded = true;
            transfer.Session?.Ended(transfer);
        }
    }
}
