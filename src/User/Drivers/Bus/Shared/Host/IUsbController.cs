#nullable enable
using System;
using DotOS.Abi;

namespace DotOS.Drivers.Usb.Host
{
    /// <summary>
    /// What <see cref="UsbDevices"/> and <see cref="UsbTransfers"/> ask of a kind of host controller (#132). All but <see cref="Post"/> is called on its
    /// worker. A command that the controller does not carry out leaves <see cref="IsBroken"/>.
    /// </summary>
    internal interface IUsbController
    {
        /// <summary>The controller has to be reset: until then it has all the memory that it was given.</summary>
        bool IsBroken { get; set; }

        /// <summary>From any thread: has the worker do it soon, also while it waits for something. It must not wait itself.</summary>
        void Post(Action what);

        /// <summary>Once the worker is not in the middle of something else, in order.</summary>
        void Later(Action what);

        /// <summary>While transfers go on. <see cref="Status.DeviceError"/> when the controller breaks down meanwhile.</summary>
        Status WaitFor(Func<bool> isDone);

        /// <summary>The ports that had to wait for a hub's driver.</summary>
        void LookAtPostponed();

        /// <summary>Gives a device its <see cref="UsbDevice.Slot"/> and the memory for it, and its default pipe if it has none. It has no address yet.</summary>
        Status Enter(UsbDevice device);

        /// <summary>Has the device, which was reset, take an address.</summary>
        Status Address(UsbDevice device);

        /// <summary>What the device answers to.</summary>
        uint AddressOf(UsbDevice device);

        /// <summary>The default pipe's <see cref="UsbPipe.PacketBytes"/> is known now.</summary>
        Status UpdateDefault(UsbDevice device);

        /// <summary>A pipe for one of its endpoints, which <see cref="Configure"/> brings into use; null without memory.</summary>
        UsbPipe? Open(UsbDevice device, UsbEndpoint endpoint);

        /// <summary>All pipes start afresh.</summary>
        Status Configure(UsbDevice device);

        /// <summary><see cref="UsbDevice.HubPorts"/> and <see cref="UsbDevice.ThinkTime"/> are known now.</summary>
        Status SetHub(UsbDevice device);

        /// <summary>Takes the slot from a device. False when the controller may still use its memory.</summary>
        bool Leave(UsbDevice device);

        /// <summary>It was reset, and has none of the devices any more.</summary>
        void Forget();

        /// <summary>Does nothing with the pipe any more, once this is done. False when it may.</summary>
        bool Halt(UsbPipe pipe);

        /// <summary>After <see cref="Halt"/>, with nothing in the pipe. With <paramref name="isAfresh"/> it also counts packets from the start.</summary>
        Status Continue(UsbPipe pipe, bool isAfresh);

        /// <summary>Whether the pipe takes one more beside those in <see cref="UsbPipe.Active"/>.</summary>
        bool HasRoom(UsbPipe pipe, UsbTransfer next);

        /// <summary>Hands a transfer over, with its pages. It is begun with <see cref="Start"/>.</summary>
        void Put(UsbPipe pipe, UsbTransfer transfer);

        void Start(UsbPipe pipe);

        /// <summary>Something is asked of the device.</summary>
        void Use(UsbDevice device);

        /// <summary>False when it sleeps and does not wake, or is gone.</summary>
        bool Wake(UsbDevice device);

        /// <summary>Whether it may sleep is up to the controller.</summary>
        void LookForIdle(UsbDevice device);
    }
}
