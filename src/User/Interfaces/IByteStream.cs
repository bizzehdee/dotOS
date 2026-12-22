using System;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// A two-way stream of bytes to something outside the machine (#61): what a serial-like device publishes for one client
    /// at a time, such as the Debug subsystem on a virtio console. Nothing about the other end is known, so what comes in is
    /// untrusted.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IByteStream
    {
        public const ushort Protocol = 0x000D;

        /// <summary>The most bytes one call carries either way.</summary>
        public const int MaxBytes = 512;

        /// <summary>
        /// Sends all of <paramref name="data"/>, in order; <see cref="Status.TimedOut"/> when the other end takes nothing for a
        /// few seconds, after which part of it may have gone.
        /// </summary>
        [IpcMethod(1)]
        Status Write(ReadOnlySpan<byte> data);

        /// <summary>What has arrived, at most <see cref="MaxBytes"/>; <see cref="Status.WouldBlock"/> when nothing has.</summary>
        [IpcMethod(2)]
        Status Read(out byte[] data);

        /// <summary>
        /// Bit <paramref name="bit"/> of <paramref name="ready"/> is signalled whenever bytes arrive, instead of any earlier
        /// caller's; and at once, so that what came before is read too.
        /// </summary>
        [IpcMethod(3)]
        Status Watch(Notification ready, ulong bit);
    }
}
