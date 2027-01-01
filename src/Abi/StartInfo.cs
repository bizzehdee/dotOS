using System.Runtime.InteropServices;

namespace DotOS.Abi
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

        public const ulong CurrentVersion = 7;

        /// <summary>The longest argument string the kernel passes.</summary>
        public const int ArgumentsCapacity = 128;

        /// <summary>The most initial handles a process is given (#33); version 6 (#215) has room for sixteen.</summary>
        public const int InitialHandlesCapacity = 16;

        /// <summary>Initial handle slots, in order: the process itself, its address space, its main thread; then what its creator granted.</summary>
        public const int ProcessHandle = 0;
        public const int AddressSpaceHandle = 1;
        public const int ThreadHandle = 2;

        /// <summary>Byte offsets of later fields, for writing them into a process's memory (tests/Host checks them).</summary>
        public const int InitialHandleCountOffset = 200;
        public const int InitialHandlesOffset = 208;
        public const int AddressBitsOffset = 336;
        public const int BootVolumeOffset = 344;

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

        /// <summary>Version 2 (#33): how many of <see cref="InitialHandles"/> are valid.</summary>
        public ulong InitialHandleCount;

        public fixed ulong InitialHandles[InitialHandlesCapacity];

        /// <summary>
        /// Version 3 (#42): the user half's size, 2^<see cref="AddressBits"/> bytes. The runtime owns the window
        /// <c>UserLayout.RuntimeWindowLow</c> to <c>UserLayout.RuntimeWindowHigh</c> it gives, where the kernel places nothing.
        /// </summary>
        public ulong AddressBits;

        /// <summary>
        /// Version 4 (#77): the partition the kernel was loaded from, for Init alone; all zeros for others, and when it is unknown. Version 7 (#166): whether the boot loader
        /// is on it.
        /// </summary>
        public BootVolumeId BootVolume;
    }
}
