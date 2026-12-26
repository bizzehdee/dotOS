using System.Runtime.InteropServices;

namespace DotKernel.Abi
{
    /// <summary>A GPT partition's unique GUID, its 16 bytes as they are on the disk (#77); all zeros for none.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct BootVolumeId
    {
        public ulong Low;
        public ulong High;
    }
}
