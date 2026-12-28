using System;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>What a port says of a device's speed (xHCI 1.2c §7.2.2.1.1). Higher values are faster kinds of <see cref="Super"/>.</summary>
    public enum UsbSpeed : byte
    {
        None = 0,
        Full = 1,
        Low = 2,
        High = 3,
        Super = 4,
    }

    /// <summary>
    /// One interface of a USB device (#82, plan §8), for its class driver: a session that Device hands it with the device, and that reaches
    /// nothing else. No call waits for the device: a transfer is handed in, a signal says that some have ended, and
    /// <see cref="NextEnded"/> gives them. Once the device is gone every call is <see cref="Status.DeviceRemoved"/>.
    /// <para>
    /// The data of a transfer is in a memory object of the caller's, which moves with it and comes back with <see cref="NextEnded"/>. A
    /// request without data can go without one. A transfer that is refused at once takes its memory along: only a mistake of the
    /// caller's, or a device that is gone, does that.
    /// </para>
    /// <para>
    /// An interface for communication comes with the one for its data (CDC 1.2 §5.2.3.2), as one: their descriptors behind each other, and the
    /// endpoints of both. When the second has endpoints only in another setting, the driver chooses that with a request, and
    /// calls <see cref="ClearHalt"/> for each of them, as the device begins afresh there.
    /// </para>
    /// <para>
    /// How a transfer ends: <see cref="Status.DeviceError"/> when the device refused it (a stall); <see cref="Status.TimedOut"/> when it was
    /// given up, or the device did not answer as it has to; <see cref="Status.QuotaExceeded"/> when there was no memory for it. After the
    /// first two, but not after giving up, an endpoint takes no more until <see cref="ClearHalt"/>, and what was still to come on it
    /// ends the same way. Requests are not held up by an earlier one.
    /// </para>
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IUsbInterface
    {
        public const ushort Protocol = 0x001A;

        /// <summary>The most that one transfer moves; a request moves a byte less.</summary>
        public const int MaxTransferBytes = 64 * 1024;

        /// <summary>Transfers that were handed in and not taken back.</summary>
        public const int MaxTransfers = 8;

        /// <summary>The most that <see cref="ReadDescriptors"/> gives at once.</summary>
        public const int MaxDescriptorBytes = 512;

        /// <summary>
        /// The first call: <paramref name="bits"/> of <paramref name="changed"/> are signalled whenever a transfer or hub request has ended,
        /// and when the device is gone. What an earlier driver of the interface began is given up; behind a hub everything goes.
        /// </summary>
        /// <param name="depth">How many hubs there are between the device and the controller.</param>
        /// <param name="descriptorBytes">How long the interface's descriptors are.</param>
        [IpcMethod(1)]
        Status Open(Notification changed, ulong bits, out UsbSpeed speed, out uint depth, out uint descriptorBytes);

        /// <summary>The interface's descriptor and those that belong to it, from <paramref name="offset"/>: what the device says, and only their lengths were checked.</summary>
        [IpcMethod(2)]
        Status ReadDescriptors(uint offset, out byte[] part);

        /// <summary>
        /// Moves <paramref name="bytes"/> between the start of <paramref name="buffer"/> and a bulk or interrupt endpoint of this interface.
        /// A device can send less. <see cref="Status.WouldBlock"/> when there are <see cref="MaxTransfers"/>.
        /// </summary>
        [IpcMethod(3)]
        Status Transfer(byte endpoint, uint bytes, MemoryObject buffer, out ulong transfer);

        /// <summary>
        /// A control request, with its 8 bytes in <paramref name="setup"/>, the first in the lowest (USB 2.0 §9.3), and its data at the start of
        /// <paramref name="buffer"/>. <see cref="Status.MissingRights"/> for one that would touch another interface or how the device is set
        /// up, but for that setting; one to the device as a whole is only for its single interface, apart from reading descriptors.
        /// </summary>
        [IpcMethod(4)]
        Status Request(ulong setup, MemoryObject buffer, out ulong transfer);

        /// <summary>The next transfer that ended, and how much of it was moved; <see cref="Status.WouldBlock"/> when there is none.</summary>
        [IpcMethod(5)]
        Status NextEnded(out ulong transfer, out Status result, out uint moved, out MemoryObject buffer);

        /// <summary>Gives up every transfer of this interface on an endpoint, or its requests (0). They still end.</summary>
        [IpcMethod(6)]
        Status GiveUp(byte endpoint);

        /// <summary>Has the endpoint start afresh, on both sides. Transfers handed in after this wait for it.</summary>
        [IpcMethod(7)]
        Status ClearHalt(byte endpoint);

        /// <summary>
        /// A hub's driver, as the four below, one at a time: <see cref="HubResult"/> says how it went. The device is a hub with so many ports,
        /// and its translator needs <paramref name="thinkTime"/> (USB 2.0 table 11-13, bits 5 and 6).
        /// </summary>
        [IpcMethod(8)]
        Status SetHub(uint ports, uint thinkTime);

        /// <summary>
        /// Before a port is reset, which leaves its device without an address: there may be one such device at a time. It is for one
        /// <see cref="AttachPort"/>. When that fails, is not asked for within <see cref="AddressMilliseconds"/>, or is taken back with
        /// <see cref="DetachPort"/>, the bus turns the port off, so that nothing answers there in another device's place.
        /// </summary>
        [IpcMethod(9)]
        Status ReserveAddress(uint port);

        public const int AddressMilliseconds = 5_000;

        /// <summary>There is a device on the port, which has just been reset: it is brought up, and gets its drivers.</summary>
        [IpcMethod(10)]
        Status AttachPort(uint port, UsbSpeed speed);

        /// <summary>There is none, or it is not to be used: what was there goes, with all that is behind it.</summary>
        [IpcMethod(11)]
        Status DetachPort(uint port);

        /// <summary>How the last of the hub's requests ended; <see cref="Status.WouldBlock"/> until it has.</summary>
        [IpcMethod(12)]
        Status HubResult(out Status result);
    }
}
