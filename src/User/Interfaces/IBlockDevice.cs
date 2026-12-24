using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// A disk (#70, plan §8.0, §11), or a volume of one (#71): numbered blocks of one size, read and written in runs. The data travels in a memory object of
    /// the caller's, which moves to the driver with the request and back with the reply, whatever the outcome; it is lost only when
    /// the driver dies with it (<see cref="Status.PeerDied"/>) or it was not one the driver can use. Memory the driver cannot pay for
    /// never leaves the caller: the request is <see cref="Status.InvalidHandle"/>, and what comes back is not valid. Only a caller
    /// with <see cref="ServiceRoles.Storage"/> gets a session.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IBlockDevice
    {
        public const ushort Protocol = 0x0014;

        /// <summary>
        /// How many blocks it has, their size in bytes (a power of 2, 512 to 4096), the most blocks one request may move, and
        /// whether it refuses writes. They stay the same while the device is there.
        /// </summary>
        [IpcMethod(1)]
        Status GetGeometry(out ulong blocks, out uint blockBytes, out uint maxBlocks, out bool isReadOnly);

        /// <summary>
        /// Reads <paramref name="count"/> blocks from <paramref name="block"/> into the start of <paramref name="buffer"/>. After
        /// anything but Ok its contents mean nothing. <see cref="Status.InvalidArgument"/> for blocks the disk does not have, more
        /// than it takes at once, or a buffer too small; <see cref="Status.DeviceError"/> when the disk could not;
        /// <see cref="Status.TimedOut"/> when it did not answer; <see cref="Status.DeviceRemoved"/> when it is gone.
        /// </summary>
        [IpcMethod(2)]
        Status Read(ulong block, uint count, MemoryObject buffer, out MemoryObject filled);

        /// <summary>
        /// Writes them from the start of <paramref name="buffer"/>. Ok says that the disk took them, not that they would outlive a
        /// loss of power: that takes a <see cref="Flush"/>. After anything else each block may hold the old data or the new.
        /// <see cref="Status.MissingRights"/> from a disk that is read-only.
        /// </summary>
        [IpcMethod(3)]
        Status Write(ulong block, uint count, MemoryObject buffer, out MemoryObject returned);

        /// <summary>Every write that had succeeded before this call is on the medium when it returns Ok.</summary>
        [IpcMethod(4)]
        Status Flush();

        /// <summary>
        /// Every write that had succeeded before this call reaches the medium before any that comes after it (#71). It says nothing of
        /// when; so it is cheap where writes are cached. A disk's driver, which has no other means, does a <see cref="Flush"/>.
        /// </summary>
        [IpcMethod(5)]
        Status Barrier();
    }
}
