#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;

namespace DotOS.Drivers.Usb.Host
{
    /// <summary>
    /// The transfers of all pipes (#82): which are the controller's, which wait, and how they end. What needs the controller to do something first is
    /// left in <see cref="UsbPipe.IsRecovering"/>, for the worker when it is not in the middle of something else.
    /// </summary>
    internal sealed class UsbTransfers
    {
        private readonly DmaPages _pages;
        private readonly IUsbController _controller;
        private readonly Action<UsbPipe> _recover;

        /// <param name="recover">Has <see cref="UsbPipe.IsRecovering"/> seen to.</param>
        public UsbTransfers(DmaPages pages, IUsbController controller, Action<UsbPipe> recover)
        {
            _pages = pages;
            _controller = controller;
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

        /// <summary>As many as the controller takes: requests go one after the other.</summary>
        public void Start(UsbPipe pipe)
        {
            var isAny = false;
            while (!pipe.IsRecovering && !pipe.IsAsleep && !pipe.IsGone && pipe.Waiting.Count != 0)
            {
                var at = pipe.IsForBus ? pipe.Waiting.FindIndex(each => each.Session == null) : 0;
                if (at < 0)
                    break;
                var next = pipe.Waiting[at];
                if (pipe.Endpoint == null ? pipe.Active.Count != 0 : !_controller.HasRoom(pipe, next))
                    break;
                pipe.Waiting.RemoveAt(at);
                var status = Prepare(next);
                if (status != Status.Ok)
                {
                    End(next, status);
                    continue;
                }

                _controller.Put(pipe, next);
                pipe.Active.Add(next);
                isAny = true;
            }

            if (isAny)
                _controller.Start(pipe);
        }

        /// <summary>The controller is done with it, and it moved what <see cref="UsbTransfer.Moved"/> says.</summary>
        public void Complete(UsbPipe pipe, UsbTransfer transfer)
        {
            pipe.Active.Remove(transfer);
            End(transfer, Status.Ok);
            Start(pipe);
        }

        /// <summary>The controller goes no further in this pipe, because of an error.</summary>
        /// <param name="isStall">The device said so.</param>
        public void Fail(UsbPipe pipe, bool isStall)
        {
            if (pipe.IsHalted || pipe.Active.Count == 0)
                return;
            pipe.IsHalted = true;
            var status = isStall ? Status.DeviceError : Status.TimedOut;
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
        /// The controller has forgotten the pipe (#109). What it had is done from the start once the device is back, unless it was to end anyway: the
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
            pipe.IsHalted = false;
            pipe.IsAsleep = true;
            pipe.IsForBus = false;
            pipe.Slot = 0;
        }

        /// <summary>The controller does nothing with the pipe any more.</summary>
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

        /// <summary>How much of it is in one of its pages.</summary>
        public static int PartBytes(UsbTransfer transfer, int page)
        {
            var left = transfer.Bytes - page * DmaPages.PageBytes;
            return left < DmaPages.PageBytes ? left : DmaPages.PageBytes;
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
