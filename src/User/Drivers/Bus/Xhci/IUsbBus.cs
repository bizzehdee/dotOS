#nullable enable
using System;
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>What an interface's session asks of the controller (#82). All but <see cref="Post"/> is only called by what was posted, on the worker.</summary>
    internal interface IUsbBus
    {
        /// <summary>From any thread: has the worker do it, in order, also while it waits for something else.</summary>
        void Post(Action what);

        void Submit(UsbSession session, byte endpoint, UsbTransfer transfer);

        /// <summary>A new client: what the one before began ends.</summary>
        void Restart(UsbSession session);

        void GiveUp(UsbSession session, byte endpoint);

        void ClearHalt(UsbSession session, byte endpoint);

        /// <param name="client">For <see cref="UsbSession.HubEnded"/>, as with the three below.</param>
        void SetHub(UsbSession session, ulong client, uint ports, uint thinkTime);

        void ReserveAddress(UsbSession session, ulong client, uint port);

        void AttachPort(UsbSession session, ulong client, uint port, UsbSpeed speed);

        void DetachPort(UsbSession session, ulong client, uint port);
    }
}
