using System.Runtime.InteropServices;

namespace DotOS.Abi
{
    /// <summary>
    /// What <c>ProcessThread</c> (#61) returns: a capability to one of a process's threads, and its number in the process.
    /// Shared by the kernel and user images; the layout is fixed.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessThreadInfo
    {
        public const int Size = 16;

        /// <summary>A capability to the thread with Manage; the caller closes it.</summary>
        public ulong Handle;

        /// <summary>Its number: 1 for a process's first thread, then counting up, never used again in that process.</summary>
        public ulong Number;
    }

    /// <summary>Limits of the debugger's calls (#61).</summary>
    internal static class DebugLimits
    {
        /// <summary>The most bytes one <c>ProcessRead</c> copies.</summary>
        public const ulong MaxReadBytes = 4096;

        /// <summary>The most bytes one <c>ProcessWrite</c> copies (#193).</summary>
        public const ulong MaxWriteBytes = 4096;
    }
}
