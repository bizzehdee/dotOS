using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Boot
{
    // The kernel runs only when started through 64-bit UEFI (plan §2, "Firmware requirements").
    internal static unsafe class FirmwareCheck
    {
        // LIMINE_FIRMWARE_TYPE_EFI64.
        private const ulong Efi64 = 2;

        public static void Require(FirmwareTypeResponse* response)
        {
            if (response != null && response->FirmwareType == Efi64)
            {
                KernelLog.WriteLine("firmware: UEFI");
                return;
            }

            KernelLog.Write("boot stopped: not started through 64-bit UEFI (Limine firmware type ");
            if (response == null)
                KernelLog.Write("none");
            else
                KernelLog.WriteDecimal(response->FirmwareType);
            KernelLog.WriteLine(")");
            KernelStop.Stop(EmulatorExit.Failure);
        }
    }
}
