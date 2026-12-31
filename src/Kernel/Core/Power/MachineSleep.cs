using DotKernel.Core.Boot;
using DotKernel.Core.Hardware;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Mm;
using DotKernel.Core.Smp;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Power
{
    /// <summary>
    /// Suspends the machine to memory and comes back (#109). Whoever asks has stopped the drivers and the other CPUs before.
    /// </summary>
    internal static unsafe class MachineSleep
    {
        /// <summary>Returns once the machine is awake again. Every thread goes on, and to all of them no time has passed.</summary>
        public static SleepResult Enter(byte typeA, byte typeB)
        {
            // An IOMMU forgets its tables too, and until it has them back devices would reach all of memory.
            if (Cpus.OnlineCount != 1 || Iommus.Count != 0 || !IsVectorSafe())
                return SleepResult.NotPossible;
            var state = HalCpu.SaveAndDisableInterrupts();
            var result = Cpus.CurrentIndex == Cpus.BootIndex ? HalPlatform.Sleep(InterruptStartup.Platform, typeA, typeB) : SleepResult.NotPossible;
            if (result == SleepResult.Woken)
            {
                CpuPower.ApplyHere();
                // Whatever the timer was set for is lost: it goes off now, and is set again for what is next.
                HalTimer.ArmOneShot(1);
            }

            HalCpu.RestoreInterrupts(state);
            return result;
        }

        // The kernel writes there, so it has to be the firmware's memory, which the direct map holds.
        private static bool IsVectorSafe()
        {
            if (!FirmwareTables.TryOpenAcpi(out var tables, out _) || !tables.TryFind(Fadt.Signature, out var table, out var length))
                return false;
            var facs = Fadt.ReadFacs(table, length);
            return facs != 0 && HardwareRegistry.ClassifyFirmware(facs & ~(HardwareRules.PageBytes - 1)) == FirmwarePage.Memory;
        }
    }
}
