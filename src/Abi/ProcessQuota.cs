using System.Runtime.InteropServices;

namespace DotKernel.Abi
{
    /// <summary>
    /// What <c>ProcessCreate</c> carves from the caller's quota for the new process (#38): every part must be at least 1.
    /// Shared by the kernel and user images.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessQuota
    {
        public const int Size = 32;

        public ulong MemoryBytes;
        public ulong Threads;
        public ulong Capabilities;
        public ulong CpuWeight;
    }
}
