using System.Runtime.InteropServices;

namespace DotOS.Abi
{
    /// <summary>
    /// A GPT partition's unique GUID, its 16 bytes as they are on the disk (#77); all zeros for none. And whether the machine's firmware starts the system from it (#166).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct BootVolumeId
    {
        public ulong Low;
        public ulong High;

        /// <summary>1 when the boot loader is there, too; 0 on a Raspberry Pi, whose card has the kernel.</summary>
        public ulong HasLoader;
    }
}
