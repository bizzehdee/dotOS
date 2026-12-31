#nullable enable
using System;
using DotOS.Abi;
using DotOS.Drivers.Usb.Host;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>
    /// Suspends a disk on one of the controller's own ports while nothing is asked of it (#234; xHCI 1.2c §4.15), and wakes it for the next request.
    /// Other devices stay awake: they have a request under way at all times, or would have to wake the machine by themselves. On the controller's worker.
    /// </summary>
    internal sealed class UsbSleep
    {
        /// <summary>Longer than FileSystem keeps back what was written.</summary>
        public const ulong IdleMilliseconds = 10_000;

        private const byte MassStorage = 8;
        private const uint SuspendFlag = 1 << 23;

        private readonly XhciController _controller;
        private readonly IUsbHost _host;
        private readonly UsbTransfers _transfers;

        public UsbSleep(XhciController controller, IUsbHost host, UsbTransfers transfers)
        {
            _controller = controller;
            _host = host;
            _transfers = transfers;
        }

        /// <summary>Something is asked of the device. One that sleeps is woken when the worker comes to it, and what was asked waits until then.</summary>
        public void Use(UsbDevice device)
        {
            device.UsedAt = _host.Milliseconds;
            if (device.IsAsleep)
                _controller.Later(() => Wake(device));
        }

        public void Look(UsbDevice device)
        {
            if (device.IsAsleep || !MaySleep(device))
                return;
            // First, so that what is asked for from here on waits.
            SetAsleep(device, true);
            foreach (var pipe in device.Pipes)
            {
                // One that nothing went through is stopped already, and refuses.
                if (pipe != null && !_controller.IsBroken)
                    _controller.Command(0, Trb.ControlOf(TrbType.StopEndpoint) | SuspendFlag | pipe.Slot << 24 | (uint)pipe.Index << 16);
            }

            if (_controller.IsBroken)
                return;
            if (!_controller.Suspend(device.Root))
            {
                Wake(device);
                return;
            }

            if (!device.HasSlept)
                _host.Log("port " + device.Name + ": sleeps while nothing uses it");
            device.HasSlept = true;
        }

        /// <summary>False when it does not wake, or is gone: then its port is looked at next, and ends everything that waits.</summary>
        public bool Wake(UsbDevice device)
        {
            if (!device.IsAsleep)
                return !device.IsGone;
            if (device.IsGone || _controller.IsBroken || device.Root.NeedsReset)
                return false;
            if (!_controller.Resume(device.Root))
                return false;
            device.UsedAt = _host.Milliseconds;
            SetAsleep(device, false);
            foreach (var pipe in device.Pipes)
            {
                if (pipe != null)
                    _transfers.Start(pipe);
            }

            return true;
        }

        private bool MaySleep(UsbDevice device)
        {
            if (device.Hub != null || device.HubPorts != 0 || device.Sessions.Count == 0 || _host.Milliseconds - device.UsedAt < IdleMilliseconds)
                return false;
            foreach (var session in device.Sessions)
            {
                if (session.Interface.Class != MassStorage)
                    return false;
            }

            foreach (var pipe in device.Pipes)
            {
                if (pipe != null && (pipe.IsRecovering || pipe.Active.Count + pipe.Waiting.Count != 0))
                    return false;
            }

            return true;
        }

        private static void SetAsleep(UsbDevice device, bool isAsleep)
        {
            device.IsAsleep = isAsleep;
            foreach (var pipe in device.Pipes)
            {
                if (pipe != null)
                    pipe.IsAsleep = isAsleep;
            }
        }
    }
}
