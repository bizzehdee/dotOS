using System.Runtime.InteropServices;

namespace DotKernel.Abi
{
    /// <summary>
    /// What a new process finds at the address in its first argument register (#30): placed by the kernel near the top
    /// of the initial stack. Shared by the kernel and user images; the user runtime's entry stubs read
    /// <see cref="Random"/> by its offset (48), so the field order is fixed.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct StartInfo
    {
        /// <summary>"DKSTART\0" as a little-endian word.</summary>
        public const ulong ExpectedMagic = 0x0054_5241_5453_4B44;

        public const ulong CurrentVersion = 1;

        /// <summary>The longest argument string the kernel passes.</summary>
        public const int ArgumentsCapacity = 128;

        public ulong Magic;
        public ulong Version;

        /// <summary>Where the image was loaded (its lowest segment's page).</summary>
        public ulong ImageBase;

        /// <summary>The initial stack's lowest and one-past-highest address; an unmapped guard page lies below it.</summary>
        public ulong StackLow;
        public ulong StackHigh;

        /// <summary>The initial thread's TLS register value, 0 when the image has no TLS.</summary>
        public ulong ThreadPointer;

        /// <summary>16 random bytes from the kernel's entropy, for the stack cookie (offset 48).</summary>
        public fixed byte Random[16];

        /// <summary>How many bytes of <see cref="Arguments"/> hold the argument string (ASCII, no terminator).</summary>
        public ulong ArgumentsLength;

        public fixed byte Arguments[ArgumentsCapacity];
    }
}
