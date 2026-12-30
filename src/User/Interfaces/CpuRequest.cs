namespace DotOS.Interfaces
{
    /// <summary>What is asked about a CPU (#101): how it is, or that it stops or starts.</summary>
    public enum CpuRequest : byte
    {
        Look = 0,
        TakeOffline = 1,
        BringBack = 2,
    }

    /// <summary>A request about a CPU as the bits of the notification with which Power tells Init. One is under way at a time, so no two mix.</summary>
    public static class CpuRequestBits
    {
        private const ulong IsRequest = 4;                  // beside IPower's bits for stopping
        private const int RequestShift = 8;
        private const int CpuShift = 16;
        private const ulong RequestMask = 3;
        private const ulong CpuMask = 63;

        public const uint MaxCpus = 64;

        public static ulong Pack(uint cpu, CpuRequest request) => IsRequest | (ulong)request << RequestShift | (ulong)cpu << CpuShift;

        public static bool TryUnpack(ulong bits, out uint cpu, out CpuRequest request)
        {
            cpu = (uint)(bits >> CpuShift & CpuMask);
            request = (CpuRequest)(bits >> RequestShift & RequestMask);
            return (bits & IsRequest) != 0;
        }
    }
}
