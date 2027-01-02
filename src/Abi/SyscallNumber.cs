namespace DotOS.Abi
{
    /// <summary>
    /// The kernel's syscall numbers (plan §7), the same on every architecture. Shared by the kernel and user images,
    /// which compile this file in, so the two cannot drift apart. The ABI is private to the user runtime,
    /// subsystems, drivers and API subsystems (plan §2). 0 is never a call.
    /// </summary>
    /// <remarks>
    /// <b>A number, once assigned, never changes and is never reused</b> (plan §21, decided 2026-12-17), so a program
    /// built against an older kernel keeps calling the same thing. A new call takes the next number after the highest
    /// ever assigned, and <see cref="Count"/> moves up with it; the gaps between the first groups (6–9, 14–19, 27–29,
    /// 36–39, 47–49, 52–54, 57–59) stay unused for ever. A call that is withdrawn keeps its number, which then returns
    /// <c>InvalidSyscall</c>. <c>SyscallNumberTests</c> (tests/Host) pins every assigned number.
    /// </remarks>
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

        // Assigned in M7 (#35), after the highest ever assigned.
        EndpointCreate = 67,
        IpcBufferSet = 68,
        NotificationCreate = 69,
        CapGrant = 70,
        ProcessExitStatus = 71,
        QuotaGet = 72,

        // Assigned in M8 (#44, #48).
        ProcessExit = 73,
        RandomGet = 74,

        // Assigned in M9 (#54).
        HardwareCreate = 75,

        // Assigned in M9 (#56): monotonic nanoseconds, for the Time subsystem and any timing.
        ClockGet = 76,

        // Assigned in M9 (#56): ends another process, for the Process subsystem and supervisors.
        ProcessKill = 77,

        // Assigned in M9 (#57): closes an endpoint with a reason, for a driver whose device was removed.
        EndpointShut = 78,

        // Assigned in M9 (#60): the kernel's log ring for the Log subsystem, and how a process ended for its supervisor.
        KernelLogRead = 79,
        ProcessExitRecord = 80,

        // Assigned in M9 (#125): a creator names the process it made, for the logs and fault reports.
        ProcessSetName = 81,

        // Assigned in M9 (#61): a debugger finds a process's threads and reads its memory.
        ProcessThread = 82,
        ProcessRead = 83,

        // Assigned in M9 (#149): Console types and prints on the serial port the kernel keeps.
        SerialRead = 84,
        SerialWrite = 85,

        // Assigned in M10 (#63): the ACPI subsystem's operation regions.
        FirmwareRegionAccess = 86,

        // Assigned in M10 (#66): the ACPI interrupt and the lock shared with the firmware.
        FirmwareEvent = 87,

        // Assigned in M11 (#79): turns the machine off or restarts it.
        MachineStop = 88,

        // Assigned in M15 (#101): stops a CPU, or starts it again.
        MachineCpu = 89,

        // Assigned in M15 (#102): MachinePower(root, profile), how the CPUs weigh speed against energy.
        MachinePower = 90,

        // Assigned after M17 (#229): how many CPUs are on, for a program that wants to know how many threads are worth starting.
        CpuCount = 91,

        // Assigned after M17 (#193): a debugger writes breakpoints into a process's code, and changes its data.
        ProcessWrite = 92,

        // Assigned after M17 (#194): a debugger runs a thread for one instruction.
        ThreadStep = 93,

        /// <summary>One past the highest number: the size of the kernel's table.</summary>
        Count = 94,
    }
}
