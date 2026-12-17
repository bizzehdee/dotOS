using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// Logs the speculative-execution measures in place and what the CPU reports about the rest (#32, decided
    /// 2026-12-17): the syscall boundary's are applied; KPTI and Spectre v2 controls are #113, so a CPU that is, or may
    /// be, exposed gets a warning naming it.
    /// </summary>
    internal static class SpeculationReportWriter
    {
        public static void Write()
        {
            KernelLog.WriteLine("speculation: syscall number clamped (Spectre v1), kernel values cleared from registers on return");
            var report = HalCpu.Speculation;
            WriteLine("Meltdown", report.Meltdown, report.MeltdownSource, "page-table isolation");
            WriteLine("Spectre v2", report.BranchTarget, report.BranchTargetSource, "branch target controls");
        }

        private static void WriteLine(string name, SpeculationStatus status, string source, string missing)
        {
            if (status != SpeculationStatus.NotAffected)
                KernelLog.Write("warning: ");
            KernelLog.Write("speculation: ");
            KernelLog.Write(name);
            KernelLog.Write(status switch
            {
                SpeculationStatus.NotAffected => ": not affected (",
                SpeculationStatus.MitigationAvailable => ": hardware mitigation available but not enabled (",
                SpeculationStatus.Affected => ": affected (",
                _ => ": not reported by the CPU (",
            });
            KernelLog.Write(source);
            KernelLog.Write(")");
            if (status != SpeculationStatus.NotAffected)
            {
                KernelLog.Write("; ");
                KernelLog.Write(missing);
                KernelLog.Write(" not yet applied (#113)");
            }

            KernelLog.WriteLine();
        }
    }
}
