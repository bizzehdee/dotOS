using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The Storage subsystem (#71, plan §8.2, §11): finds each disk's partitions and gives sessions to them through a write-back cache.
    /// A volume is a partition, or a whole disk with a filesystem and no table; it lasts until its disk or its driver goes, and then
    /// each session gives <see cref="Status.DeviceRemoved"/>.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IStorage
    {
        public const ushort Protocol = 0x0015;

        /// <summary>Init's badge; only Init may hand over the initrd (#76).</summary>
        public const ulong InitBadge = 2;

        /// <summary>The disk of <see cref="UseInitrd"/>, whose one volume is <c>initrd.p0</c>.</summary>
        public const string InitrdDisk = "initrd";

        /// <summary>What <see cref="WatchVolumes"/> signals.</summary>
        public const ulong VolumesChangedBit = 1;

        /// <summary>
        /// Storage or Admin: the volume that was found first after <paramref name="after"/> (0 to begin). Each has a greater
        /// <paramref name="number"/> than any before, also when it is the same volume found again, so a walk never misses one that stays.
        /// Its name is <c>&lt;disk&gt;.p&lt;number&gt;</c>, with 0 for a whole
        /// disk, and may be another volume's later; <paramref name="id"/> is the partition's own where the table has one (GPT's
        /// unique GUID, or MBR's disk signature and number), and <paramref name="type"/> GPT's type GUID or MBR's two digits.
        /// <paramref name="label"/> and <paramref name="id"/> are whatever the disk says. <see cref="Status.NotFound"/> past the last.
        /// </summary>
        [IpcMethod(1)]
        Status NextVolume(ulong after, out ulong number, out string name, out string type, out string id, out string label, out ulong firstBlock, out ulong blocks,
            out uint blockBytes, out bool isReadOnly);

        /// <summary>
        /// Storage: a session to the volume, which speaks <see cref="IBlockDevice"/> and reaches that volume alone.
        /// <see cref="Status.DeviceRemoved"/> when its disk has no driver any more (#164), also while the volume is still listed: it goes soon.
        /// </summary>
        [IpcMethod(2)]
        Status OpenVolume(string name, out Endpoint session);

        /// <summary>
        /// Storage or Admin: <see cref="VolumesChangedBit"/> of <paramref name="changed"/>, instead of any earlier one from the same
        /// badge, is signalled whenever volumes come or go, and at once.
        /// </summary>
        [IpcMethod(3)]
        Status WatchVolumes(Notification changed);

        /// <summary>
        /// Init only, once: a copy of the initrd (#76), moved to Storage, which has it as a read-only disk. <see cref="Status.QuotaExceeded"/>
        /// when there is no memory to map it.
        /// </summary>
        [IpcMethod(4)]
        Status UseInitrd(MemoryObject archive);
    }
}
