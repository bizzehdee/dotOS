using System.Runtime.InteropServices;

namespace DotKernel.Abi
{
    /// <summary>What <c>KernelLogRead</c> reads and writes (#60): the caller's buffer, and where the copy started and ended.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct KernelLogInfo
    {
        public const int Size = 32;

        /// <summary>In: the user address to copy to.</summary>
        public ulong Buffer;

        /// <summary>In: at most how many bytes.</summary>
        public ulong Length;

        /// <summary>Out: where the copy started, later than asked when those bytes were already overwritten.</summary>
        public long Start;

        /// <summary>Out: where it ended, the position to read from next.</summary>
        public long Next;
    }

    /// <summary>How a process ended (#60), as <c>ProcessExitRecord</c> writes it for its supervisor.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ExitRecordInfo
    {
        public const int Size = 64;
        public const int NameBytes = 24;

        /// <summary>0 still running, 1 exited, 2 a fault killed it, 3 killed.</summary>
        public ulong End;

        /// <summary>Its exit code, when it exited.</summary>
        public ulong Code;

        /// <summary>For a fault: where it happened, and the address it touched when <see cref="HasAddress"/>.</summary>
        public ulong ProgramCounter;

        public ulong Address;

        public ulong HasAddress;

        /// <summary>For a fault: the trap's name, ASCII, zero-padded.</summary>
        public fixed byte Name[NameBytes];
    }
}
