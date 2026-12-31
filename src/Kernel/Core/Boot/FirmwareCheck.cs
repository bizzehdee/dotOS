using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Boot
{
    // The kernel runs only when started through 64-bit UEFI (plan §2, "Firmware requirements"), or by our own boot shim on a Raspberry Pi (#128).
    internal static unsafe class FirmwareCheck
    {
        public static void Require(FirmwareTypeResponse* response)
        {
            if (response != null && response->FirmwareType == FirmwareKind.Efi64)
            {
                KernelLog.WriteLine("firmware: UEFI");
                return;
            }

            if (response != null && response->FirmwareType == FirmwareKind.RaspberryPi)
            {
                KernelLog.WriteLine("firmware: Raspberry Pi");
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
