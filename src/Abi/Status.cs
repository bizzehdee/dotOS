namespace DotKernel.Abi
{
    /// <summary>
    /// What a syscall returns in its status register (plan §7): 0 for success, a reason otherwise. The same values on
    /// every architecture; shared by the kernel and user images. Values are permanent: append only.
    /// </summary>
    public enum Status : ulong
    {
        Ok = 0,

        /// <summary>No call has that number.</summary>
        InvalidSyscall = 1,

        /// <summary>The call exists in the ABI but this kernel does not implement it yet.</summary>
        NotImplemented = 2,

        /// <summary>An argument is out of its range.</summary>
        InvalidArgument = 3,

        /// <summary>A pointer argument names memory the caller may not use that way: outside its user half, unmapped, or without the access needed.</summary>
        InvalidAddress = 4,

        /// <summary>The handle names no capability of this process: never valid, closed, or stale (its slot reused). #33.</summary>
        InvalidHandle = 5,

        /// <summary>The capability names another kind of object than the call needs.</summary>
        WrongType = 6,

        /// <summary>The capability lacks a right the call needs.</summary>
        MissingRights = 7,

        /// <summary>The process has used up the quota the call would charge (#38).</summary>
        QuotaExceeded = 8,

        /// <summary>The other side of the IPC is gone (#40).</summary>
        PeerDied = 9,

        /// <summary>The call would have to wait, and was asked not to.</summary>
        WouldBlock = 10,

        /// <summary>A wait's timeout ran out first (#41: FutexWait).</summary>
        TimedOut = 11,

        /// <summary>What was asked for does not exist: a name no one registered, a program an archive does not hold (#48). Services only; no syscall returns it.</summary>
        NotFound = 12,

        /// <summary>The name or entry is taken by someone else (#48). Services only; no syscall returns it.</summary>
        AlreadyExists = 13,

        /// <summary>
        /// The device behind this endpoint was removed (#57): its server closed it with <c>EndpointShut</c>, as a driver does
        /// for each endpoint it published once Device removes the device.
        /// </summary>
        DeviceRemoved = 14,

        /// <summary>The device reported that it could not do it, as a disk does for a bad sector (#70). Services only; no syscall returns it.</summary>
        DeviceError = 15,

        /// <summary>The volume has no room left (#75). Services only; no syscall returns it.</summary>
        NoSpace = 16,

        /// <summary>The directory still holds something, so it cannot be removed (#75). Services only; no syscall returns it.</summary>
        NotEmpty = 17,
    }
}
