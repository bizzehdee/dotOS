using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Processes
{
    /// <summary>
    /// How <see cref="ProgramArchive.Start"/> starts a program (#48): its argument string, its quota, out of the
    /// creator's, and up to <see cref="MaxGrants"/> capabilities it starts with. A grant carries the rights the creator's
    /// capability has, without Transfer unless the rights asked for include it, so by default a child cannot pass on
    /// what it was given.
    /// </summary>
    public sealed class ProgramOptions
    {
        /// <summary>The initial handles left after the process, address space and thread slots.</summary>
        public const int MaxGrants = StartInfo.InitialHandlesCapacity - 3;

        /// <summary>The longest argument string, in ASCII characters.</summary>
        public const int MaxArgumentsLength = StartInfo.ArgumentsCapacity;

        public const ulong DefaultMemoryBytes = 16UL * 1024 * 1024;
        public const ulong DefaultThreads = 16;
        public const ulong DefaultCapabilities = 64;

        /// <summary>
        /// A child's CPU weight is carved from its creator's (#38), and a root process such as Init has the kernel's 1024 in
        /// all: a sixteenth leaves room for many children.
        /// </summary>
        public const ulong DefaultCpuWeight = 64;

        private readonly ulong[] _grants = new ulong[MaxGrants];
        private readonly Rights[] _rights = new Rights[MaxGrants];

        /// <summary>The argument string its <c>Main</c> gets, split at spaces: printable ASCII, at most <see cref="MaxArgumentsLength"/> characters.</summary>
        public string Arguments { get; set; } = string.Empty;

        /// <summary>The most memory that it may use: a ceiling, for which nothing is set aside.</summary>
        public ulong MemoryBytes { get; set; } = DefaultMemoryBytes;

        /// <summary>What is set aside for its own use, out of the creator's (#257); none by default, and never more than <see cref="MemoryBytes"/>.</summary>
        public ulong MemoryGuaranteed { get; set; }

        /// <summary>What it has to leave free for others when it takes more than is set aside for it.</summary>
        public ulong MemoryHeadroom { get; set; }

        public ulong Threads { get; set; } = DefaultThreads;

        public ulong Capabilities { get; set; } = DefaultCapabilities;

        public ulong CpuWeight { get; set; } = DefaultCpuWeight;

        /// <summary>
        /// Starts it suspended, before its first instruction, for a debugger (#204): it runs once that has resumed its one thread
        /// (<see cref="DebuggedThread.Resume"/>).
        /// </summary>
        public bool IsHeld { get; set; }

        public int GrantCount { get; private set; }

        /// <summary>
        /// The API subsystem the image must name in its <c>.note.dotos.subsystem</c> note (#49), such as <c>native</c>;
        /// null to start it whatever it names. An image without the note, or naming another, is refused.
        /// </summary>
        public string RequiredSubsystem { get; set; }

        /// <summary>Gives the program <paramref name="endpoint"/>, with the rights it carries but Transfer, as its next initial handle; false when every slot is taken.</summary>
        public bool Grant(Endpoint endpoint) => Add(endpoint.Handle, Rights.All & ~Rights.Transfer);

        /// <summary>As <see cref="Grant(Endpoint)"/>, with at most <paramref name="rights"/>.</summary>
        public bool Grant(Endpoint endpoint, Rights rights) => Add(endpoint.Handle, rights);

        public bool Grant(Notification notification) => Add(notification.Handle, Rights.All & ~Rights.Transfer);

        public bool Grant(Notification notification, Rights rights) => Add(notification.Handle, rights);

        /// <summary>Hardware capabilities for a driver (#53), with at most <paramref name="rights"/>.</summary>
        public bool Grant(Hardware.MmioRegion region, Rights rights) => Add(region.Handle, rights);

        public bool Grant(Hardware.IoPortRange range, Rights rights) => Add(range.Handle, rights);

        public bool Grant(Hardware.IrqHandler handler, Rights rights) => Add(handler.Handle, rights);

        public bool Grant(Hardware.DeviceGrant grant, Rights rights) => Add(grant.Handle, rights);

        /// <summary>Any capability (#56: the Process subsystem passes on what its caller gives), with at most <paramref name="rights"/>.</summary>
        public bool Grant(Capability capability, Rights rights) => Add(capability.Handle, rights);

        /// <summary>
        /// An empty initial handle (#59): keeps the next grants in their fixed slots when a program may not have this one, as
        /// ApiNative does for an undeclared service. The program sees handle 0 there.
        /// </summary>
        public bool GrantEmpty()
        {
            if (GrantCount >= MaxGrants)
                return false;
            _grants[GrantCount] = 0;
            _rights[GrantCount] = Rights.None;
            GrantCount++;
            return true;
        }

        internal ulong GrantHandle(int index) => _grants[index];

        internal Rights GrantRights(int index) => _rights[index];

        private bool Add(ulong handle, Rights rights)
        {
            if (GrantCount >= MaxGrants || handle == 0)
                return false;
            _grants[GrantCount] = handle;
            _rights[GrantCount] = rights;
            GrantCount++;
            return true;
        }
    }
}
