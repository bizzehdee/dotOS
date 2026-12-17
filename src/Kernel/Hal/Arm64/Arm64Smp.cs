using System.Threading;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Hal.Arm64
{
    // The CPUs Limine reports (#24). Its MP response and info blocks are in bootloader-reclaimable memory:
    // the hardware IDs are copied here, and the info blocks are only written (to start a CPU) before the
    // kernel reclaims that memory.
    internal sealed unsafe class Arm64Smp : IHalSmp
    {
        // limine_mp_response (aarch64: revision, flags, bsp_mpidr, cpu_count, cpus)
        private const int ResponseCount = 24;
        private const int ResponseCpus = 32;

        // limine_mp_info (aarch64: u32 processor_id, u32 reserved1, mpidr, reserved, goto_address, extra_argument)
        private const int InfoHardwareId = 8;
        private const int InfoGotoAddress = 24;
        private const int InfoExtraArgument = 32;

        private static CpuTable s_cpus;
        private static int s_count = 1;
        private static int s_reported = 1;
        private static int s_boot;

        private Arm64Smp()
        {
        }

        public static int CpuCount => s_count;

        public static int ReportedCount => s_reported;

        public static int BootCpuIndex => s_boot;

        public static string IpiName => Arm64Irq.IpiName;

        public static void Initialise(Requests* requests)
        {
            var response = requests->Mp.Response;
            if (response == null)
            {
                s_cpus.HardwareId[0] = 0;   // one CPU: no IPI ever needs it
                return;
            }

            var bootId = *(ulong*)(response + 16);
            var reported = *(ulong*)(response + ResponseCount);
            var infos = *(byte***)(response + ResponseCpus);
            s_reported = (int)reported;
            s_count = reported > IHalSmp.MaxCpus ? IHalSmp.MaxCpus : (int)reported;
            for (var i = 0; i < s_count; i++)
            {
                var info = infos[i];
                s_cpus.Info[i] = (long)info;
                s_cpus.ProcessorUid[i] = *(uint*)info;
                s_cpus.HardwareId[i] = *(ulong*)(info + InfoHardwareId);
                if (s_cpus.HardwareId[i] == bootId)
                    s_boot = i;
            }
        }

        public static ulong HardwareId(int index) => s_cpus.HardwareId[index];

        /// <summary>CPU <paramref name="index"/>'s ACPI processor UID (0 without ACPI), from Limine's processor_id.</summary>
        public static uint ProcessorUid(int index) => s_cpus.ProcessorUid[index];

        // The protocol: write extra_argument first, then publish goto_address with a release store or
        // stronger; the parked CPU reads it with acquire semantics and jumps.
        public static void Start(int index, CpuLocal* local)
        {
            var info = (byte*)s_cpus.Info[index];
            *(ulong*)(info + InfoExtraArgument) = (ulong)local;
            Interlocked.Exchange(ref *(long*)(info + InfoGotoAddress), (long)Instructions.ApEntryAddress());
        }

        public static void SendIpi(int index) => Arm64Irq.SendIpi(index, s_cpus.HardwareId[index]);

        private struct CpuTable
        {
            public fixed ulong HardwareId[IHalSmp.MaxCpus];
            public fixed long Info[IHalSmp.MaxCpus];
            public fixed uint ProcessorUid[IHalSmp.MaxCpus];
        }
    }
}
