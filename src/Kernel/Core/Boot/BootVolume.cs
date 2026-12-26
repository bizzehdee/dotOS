using DotKernel.Abi;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Boot
{
    /// <summary>The partition the kernel was loaded from (#77), which Init is told: the system's own volume is that one and no other.</summary>
    internal static unsafe class BootVolume
    {
        private static BootVolumeId s_id;

        /// <summary>Its GPT unique GUID; all zeros when it is on no GPT disk.</summary>
        public static BootVolumeId Id => s_id;

        /// <summary>Before the boot loader's memory is reclaimed.</summary>
        public static void Capture(ExecutableFileResponse* response)
        {
            var file = response == null ? null : response->ExecutableFile;
            if (file == null)
                return;
            s_id.Low = *(ulong*)file->GptPartitionUuid;
            s_id.High = *(ulong*)(file->GptPartitionUuid + 8);
        }
    }
}
