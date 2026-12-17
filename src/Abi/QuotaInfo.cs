using System.Runtime.InteropServices;

namespace DotKernel.Abi
{
    /// <summary>A process's quota as <c>QuotaGet</c> reports it (#38): each part's limit and use, and its CPU weight.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct QuotaInfo
    {
        public const int Size = 56;

        public ulong MemoryLimit;
        public ulong MemoryUsed;
        public ulong ThreadLimit;
        public ulong ThreadsUsed;
        public ulong CapabilityLimit;
        public ulong CapabilitiesUsed;
        public ulong CpuWeight;
    }
}
