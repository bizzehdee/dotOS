using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // Prints which CPU this is and the state of every feature the HAL reports.
    internal static class CpuReport
    {
        public static void Write()
        {
            var identity = HalCpu.Identity;
            KernelLog.Write("CPU: ");
            KernelLog.Write(identity.Vendor);
            KernelLog.Write(", ");
            KernelLog.Write(identity.CodeName);
            KernelLog.Write(" ");
            KernelLog.WriteHex(identity.Code, 8);
            KernelLog.WriteLine();

            for (var i = 0; i < HalCpu.FeatureCount; i++)
            {
                var feature = HalCpu.GetFeature(i);
                KernelLog.Write("  ");
                KernelLog.Write(feature.Name);
                KernelLog.Write(": ");
                KernelLog.WriteLine(StateName(feature.State));
            }
        }

        private static string StateName(FeatureState state) => state switch
        {
            FeatureState.Enabled => "enabled",
            FeatureState.Present => "present",
            _ => "absent",
        };
    }
}
