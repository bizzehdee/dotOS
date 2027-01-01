using DotOS.Abi;
using DotKernel.Core.Debug;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Boot
{
    /// <summary>The partition the kernel was loaded from (#77), which Init is told: the system's own volume is that one and no other.</summary>
    internal static unsafe class BootVolume
    {
        private const int MaxPathLength = 128;

        private static BootVolumeId s_id;

        /// <summary>Its GPT unique GUID; all zeros when it is on no GPT disk.</summary>
        public static BootVolumeId Id => s_id;

        /// <summary>Which file the kernel is from: a disk has those of two systems (#166). Before the boot loader's memory is reclaimed.</summary>
        public static void WriteReport(ExecutableFileResponse* response)
        {
            var file = response == null ? null : response->ExecutableFile;
            if (file == null || file->Path == null)
                return;
            KernelLog.Write("kernel file: ");
            var length = 0;
            while (length < MaxPathLength && file->Path[length] is > (byte)' ' and < 0x7F)
                length++;
            KernelLog.WriteRaw(file->Path, length);
            KernelLog.WriteLine();
        }

        /// <summary>Before the boot loader's memory is reclaimed.</summary>
        public static void Capture(ExecutableFileResponse* response, FirmwareTypeResponse* firmware)
        {
            var file = response == null ? null : response->ExecutableFile;
            if (file == null)
                return;
            s_id.Low = *(ulong*)file->GptPartitionUuid;
            s_id.High = *(ulong*)(file->GptPartitionUuid + 8);
            s_id.HasLoader = firmware != null && firmware->FirmwareType == FirmwareKind.Efi64 ? 1UL : 0;
        }
    }
}
