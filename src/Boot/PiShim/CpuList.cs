namespace DotOS.Boot.PiShim
{
    /// <summary>The machine's CPUs, the one that the firmware started first.</summary>
    internal unsafe struct CpuList
    {
        public const int MaxCpus = 4;

        /// <summary>MPIDR_EL1's bits that say which CPU it is.</summary>
        public const ulong AffinityMask = 0xFF_00FF_FFFF;

        private fixed ulong _infos[MaxCpus];
        private fixed ulong _releases[MaxCpus];
        private fixed ulong _stacks[MaxCpus];

        public int Count { get; private set; }

        public bool IsFull => Count == MaxCpus;

        /// <summary>One with its limine_mp_info, where the firmware's loop looks for an address to go to, and the top of its stack.</summary>
        public void Add(ulong info, ulong release, ulong stack)
        {
            _infos[Count] = info;
            _releases[Count] = release;
            _stacks[Count] = stack;
            Count++;
        }

        public ulong Info(int index) => _infos[index];

        public ulong Release(int index) => _releases[index];

        public ulong Stack(int index) => _stacks[index];
    }
}
