using System;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>What a network card can do for the stack (#86).</summary>
    [Flags]
    public enum NetOffloads : uint
    {
        None = 0,

        /// <summary>Fills in a TCP or UDP checksum of a frame it sends.</summary>
        SendChecksum = 1 << 0,

        /// <summary>Checks those of the frames it receives, and says so in each that was right.</summary>
        ReceiveChecksum = 1 << 1,

        /// <summary>Cuts a long TCP segment into frames, over IPv4 or over IPv6. It then has <see cref="SendChecksum"/> too.</summary>
        Segment4 = 1 << 2,
        Segment6 = 1 << 3,
    }

    /// <summary>What <see cref="INetDevice.NextEnded"/> gives back.</summary>
    public enum NetBatchKind : byte
    {
        None = 0,
        Sent = 1,
        Received = 2,
    }

    /// <summary>
    /// A network card (#86, plan §12): Ethernet frames, many in each batch. A batch is a memory object of at most <see cref="MaxBatchBytes"/>
    /// that is moved to the driver and back, never shared; <c>NetBatch</c> has its format. No call waits: a signal says that a batch has
    /// ended or that the link changed. A batch that is refused is lost. A mistake of the caller's does that, a card that is gone,
    /// or for a moment a driver without room for it: <see cref="Status.QuotaExceeded"/>, and the next one may do.
    /// Once the card is gone every call is <see cref="Status.DeviceRemoved"/>. Only a caller with <see cref="ServiceRoles.Network"/> gets a
    /// session, and there is one at a time.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface INetDevice
    {
        public const ushort Protocol = 0x001B;

        public const int MaxBatchBytes = 64 * 1024;

        /// <summary>The most frames in a batch.</summary>
        public const int MaxFrames = 128;

        /// <summary>Batches of each kind that were handed in and not taken back.</summary>
        public const int MaxBatches = 16;

        /// <summary>
        /// The first call: <paramref name="bits"/> of <paramref name="changed"/> are signalled whenever a batch has ended, the link has changed
        /// or the card is gone. An earlier session ends, with all that it handed in.
        /// </summary>
        /// <param name="address">The card's own, the first byte in the lowest.</param>
        /// <param name="mtu">The most bytes behind a frame's header.</param>
        [IpcMethod(1)]
        Status Open(Notification changed, ulong bits, out ulong address, out uint mtu, out NetOffloads offloads);

        /// <param name="bitsPerSecond">0 when the link is down, or the card does not know.</param>
        [IpcMethod(2)]
        Status GetLink(out bool isUp, out ulong bitsPerSecond);

        /// <summary>
        /// Sends the first <paramref name="frames"/> frames of a batch, after those handed in before. One that is not well-formed, or asks for
        /// what the card does not do, is left out. <see cref="Status.WouldBlock"/> when there are <see cref="MaxBatches"/>.
        /// </summary>
        [IpcMethod(3)]
        Status Send(MemoryObject batch, uint frames);

        /// <summary>Memory for frames that arrive; without any they are dropped. What was in it means nothing.</summary>
        [IpcMethod(4)]
        Status Receive(MemoryObject batch);

        /// <summary>
        /// The next batch that ended, in the order in which they did; <see cref="Status.WouldBlock"/> when there is none. The frames of one that was sent
        /// are with the card: that says nothing of whether they arrived.
        /// </summary>
        /// <param name="frames">How many were sent, or are in it.</param>
        [IpcMethod(5)]
        Status NextEnded(out NetBatchKind kind, out uint frames, out MemoryObject batch);
    }
}
