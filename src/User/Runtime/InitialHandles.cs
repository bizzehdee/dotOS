using DotKernel.Abi;

namespace DotKernel.User.Runtime
{
    /// <summary>
    /// The capabilities this process started with (#33, #48), as its creator put them in its start information: its
    /// process, its address space (0 for a process the runtime's loader made), its main thread, then what its creator
    /// granted, from <see cref="FirstGrant"/>.
    /// </summary>
    public static unsafe class InitialHandles
    {
        public const int Process = StartInfo.ProcessHandle;
        public const int AddressSpace = StartInfo.AddressSpaceHandle;
        public const int Thread = StartInfo.ThreadHandle;

        /// <summary>The first slot a creator's grants fill.</summary>
        public const int FirstGrant = 3;

        /// <summary>How many slots are filled.</summary>
        public static int Count => Start.Info == null ? 0 : (int)Start.Info->InitialHandleCount;

        /// <summary>The handle in slot <paramref name="index"/>; 0 for a slot that is empty or out of range.</summary>
        public static ulong Get(int index) => index >= 0 && index < Count ? Start.Info->InitialHandles[index] : 0;
    }
}
