using System.Runtime.InteropServices;

namespace DotKernel.Abi
{
    /// <summary>
    /// A thread's IPC buffer (#35, decided 2026-12-17): the words of a message past the 4 in registers, and the capabilities
    /// it carries. The sender fills <see cref="Capabilities"/> with handles to send; the receiver finds its new handles
    /// there (0 where a capability could not be delivered). Registered with IpcBufferSet. Shared by the kernel and user
    /// images; the layout is fixed.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct IpcBuffer
    {
        public const int BufferWords = 128;
        public const int MaxCapabilities = 4;

        /// <summary>Message words 4 onwards.</summary>
        public fixed ulong Words[BufferWords];

        public fixed ulong Capabilities[MaxCapabilities];

        public const int CapabilitiesOffset = BufferWords * 8;
        public const int Bytes = CapabilitiesOffset + MaxCapabilities * 8;
    }
}
