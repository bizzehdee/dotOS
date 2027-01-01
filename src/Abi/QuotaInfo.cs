using System.Runtime.InteropServices;

namespace DotOS.Abi
{
    /// <summary>A process's quota as <c>QuotaGet</c> reports it (#38): each part's limit and use, its CPU weight, and the most that was ever in use (#215).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct QuotaInfo
    {
        public const int Size = 96;

        public ulong MemoryLimit;
        public ulong MemoryUsed;
        public ulong ThreadLimit;
        public ulong ThreadsUsed;
        public ulong CapabilityLimit;
        public ulong CapabilitiesUsed;
        public ulong CpuWeight;
        public ulong MemoryPeak;
        public ulong ThreadsPeak;
        public ulong CapabilitiesPeak;

        /// <summary>What is set aside for its own use (#257).</summary>
        public ulong MemoryGuaranteed;

        /// <summary>The most that it could take now, or give to those it starts.</summary>
        public ulong MemoryAvailable;
    }
}
