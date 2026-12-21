namespace DotKernel.Ipc
{
    /// <summary>A capability to an endpoint (#46): what IPC calls go to. Pure part; the kernel calls are in HandleCalls.cs.</summary>
    public readonly partial struct Endpoint
    {
        public Endpoint(ulong handle) => Handle = handle;

        /// <summary>The handle in this process's capability table; 0 for none.</summary>
        public ulong Handle { get; }

        public bool IsValid => Handle != 0;
    }

    /// <summary>A capability to a notification (#46): a word of bits to signal and wait on.</summary>
    public readonly partial struct Notification
    {
        public Notification(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;
    }

    /// <summary>
    /// Any capability (#56): what IPC carries when the receiver passes it on without using it, such as the Process subsystem
    /// granting a child whatever its starter gives. The receiver owns it on arrival.
    /// </summary>
    public readonly partial struct Capability
    {
        public Capability(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;
    }

    /// <summary>A capability to a memory object (#46). Sending one moves it: the sender's handle is gone afterwards (P4).</summary>
    public readonly partial struct MemoryObject
    {
        public MemoryObject(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;
    }
}
