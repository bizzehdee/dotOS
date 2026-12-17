namespace DotKernel.Hal.X64
{
    /// <summary>
    /// The CPUID leaves topology needs, read once on the CPU being described (#25), so decoding is pure code
    /// the host tests feed with recorded values. A leaf the CPU does not have is simply absent: CPUID returns
    /// the highest basic leaf's data for an out-of-range leaf, so the capture checks MAX_LEAF first.
    /// </summary>
    internal unsafe struct CpuidSnapshot
    {
        public const int Capacity = 48;

        private fixed uint _leaf[Capacity];
        private fixed uint _subleaf[Capacity];
        private fixed uint _eax[Capacity];
        private fixed uint _ebx[Capacity];
        private fixed uint _ecx[Capacity];
        private fixed uint _edx[Capacity];
        private int _count;

        public void Add(uint leaf, uint subleaf, CpuidResult value)
        {
            if (_count == Capacity)
                return;
            _leaf[_count] = leaf;
            _subleaf[_count] = subleaf;
            _eax[_count] = value.Eax;
            _ebx[_count] = value.Ebx;
            _ecx[_count] = value.Ecx;
            _edx[_count] = value.Edx;
            _count++;
        }

        public readonly bool TryGet(uint leaf, uint subleaf, out CpuidResult value)
        {
            for (var i = 0; i < _count; i++)
            {
                if (_leaf[i] == leaf && _subleaf[i] == subleaf)
                {
                    value = new CpuidResult { Eax = _eax[i], Ebx = _ebx[i], Ecx = _ecx[i], Edx = _edx[i] };
                    return true;
                }
            }

            value = default;
            return false;
        }

        /// <summary>The leaf's registers, or zeros when the snapshot lacks it.</summary>
        public readonly CpuidResult Get(uint leaf, uint subleaf = 0)
        {
            TryGet(leaf, subleaf, out var value);
            return value;
        }
    }
}
