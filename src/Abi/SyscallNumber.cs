namespace DotKernel.Abi
{
    /// <summary>
    /// The kernel's syscall numbers (plan §7), the same on every architecture. Shared by the kernel and user images,
    /// which compile this file in, so the two cannot drift apart. Grouped in tens so each group can grow; numbers
    /// that a later milestone implements are fixed now. 0 is never a call. The ABI is private to the user runtime,
    /// subsystems, drivers and API subsystems (plan §2).
    /// </summary>
    internal enum SyscallNumber : ulong
    {
        None = 0,

        // Debug (M6).
        DebugPrint = 1,
        DebugBreak = 2,

        // Threads (M6) and time.
        ThreadExit = 3,
        Yield = 4,
        Sleep = 5,

        // Capabilities (M7).
        CapDuplicate = 10,
        CapClose = 11,
        CapRevoke = 12,
        CapInfo = 13,

        // IPC (M7).
        Call = 20,
        Reply = 21,
        ReplyRecv = 22,
        Send = 23,
        Recv = 24,
        NotifySignal = 25,
        NotifyWait = 26,

        // Memory (M7). MemClone and PagerBind are reserved for later API subsystems.
        MemCreate = 30,
        MemMap = 31,
        MemUnmap = 32,
        MemProtect = 33,
        MemClone = 34,
        PagerBind = 35,

        // Processes and threads (M7).
        ProcessCreate = 40,
        ThreadCreate = 41,
        ThreadStart = 42,
        ThreadSuspend = 43,
        ThreadResume = 44,
        ThreadGetState = 45,
        ThreadSetState = 46,

        // Synchronisation (M7).
        FutexWait = 50,
        FutexWake = 51,

        // Faults (M7).
        ExceptionPortBind = 55,
        ExceptionReply = 56,

        // Hardware, rights-checked (M9). IoPortGrant is x86 only.
        IrqBind = 60,
        IrqAck = 61,
        IoPortGrant = 62,
        MmioMap = 63,
        DmaAlloc = 64,
        DmaSync = 65,
        MsiConfigure = 66,

        /// <summary>One past the highest number: the size of the kernel's table.</summary>
        Count = 67,
    }
}
