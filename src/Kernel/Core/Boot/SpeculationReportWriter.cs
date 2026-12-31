using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// Logs what is done about speculative execution (#32, #113): the syscall boundary's measures, which every CPU gets, and what this
    /// CPU needs besides. One that is, or may be, exposed gets a warning.
    /// </summary>
    internal static class SpeculationReportWriter
    {
        /// <summary>Once this CPU's guards are on.</summary>
        public static void Write()
        {
            KernelLog.WriteLine("speculation: syscall number clamped (Spectre v1), kernel values cleared from registers on return");
            var report = HalCpu.Speculation;

            Begin("Meltdown", report.Meltdown is SpeculationStatus.NotReported or SpeculationStatus.Affected);
            if (report.Meltdown == SpeculationStatus.Guarded)
                KernelLog.Write("programs run on page tables without the kernel");
            else
                WriteStatus(report.Meltdown);
            WriteSource(report.MeltdownSource);

            var isGuarded = report.BranchTarget == SpeculationStatus.Guarded;
            Begin("Spectre v2", isGuarded ? report.KernelGuard == null || report.ProgramGuard == null : report.BranchTarget != SpeculationStatus.NotAffected);
            if (!isGuarded)
            {
                WriteStatus(report.BranchTarget);
                WriteSource(report.BranchTargetSource);
                return;
            }

            KernelLog.Write("kernel: ");
            KernelLog.Write(report.KernelGuard ?? "nothing");
            KernelLog.Write("; between programs: ");
            KernelLog.Write(report.ProgramGuard ?? "nothing");
            if (report.NeighbourGuard != null)
            {
                KernelLog.Write("; between hardware threads: ");
                KernelLog.Write(report.NeighbourGuard);
            }

            KernelLog.WriteLine();
        }

        private static void Begin(string name, bool isWarning)
        {
            if (isWarning)
                KernelLog.Write("warning: ");
            KernelLog.Write("speculation: ");
            KernelLog.Write(name);
            KernelLog.Write(": ");
        }

        private static void WriteStatus(SpeculationStatus status) => KernelLog.Write(status switch
        {
            SpeculationStatus.NotAffected => "not affected",
            SpeculationStatus.Affected => "affected, and nothing is done about it",
            _ => "not reported by the CPU, and nothing is done about it",
        });

        private static void WriteSource(string source)
        {
            KernelLog.Write(" (");
            KernelLog.Write(source);
            KernelLog.WriteLine(")");
        }
    }
}
