namespace DotKernel.Abi
{
    /// <summary>
    /// What a syscall returns in its status register (plan §7): 0 for success, a reason otherwise. The same values on
    /// every architecture; shared by the kernel and user images.
    /// </summary>
    internal enum Status : ulong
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
    }
}
