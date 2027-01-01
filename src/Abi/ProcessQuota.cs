using System.Runtime.InteropServices;

namespace DotOS.Abi
{
    /// <summary>
    /// The new process's quota for <c>ProcessCreate</c> (#38). Threads, capabilities and CPU weight are carved from the caller's, and memory
    /// has a ceiling and a guarantee (#257). Every part but the last two must be at least 1.
    /// Shared by the kernel and user images.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessQuota
    {
        public const int Size = 48;

        /// <summary>The most memory that it may use: a ceiling, for which nothing is set aside.</summary>
        public ulong MemoryBytes;
        public ulong Threads;
        public ulong Capabilities;
        public ulong CpuWeight;

        /// <summary>What is set aside of the caller's for the process's own use; at most <see cref="MemoryBytes"/>.</summary>
        public ulong MemoryGuaranteed;

        /// <summary>What it has to leave free for others when it takes more than its guarantee. It has at least its creator's.</summary>
        public ulong MemoryHeadroom;
    }
}
