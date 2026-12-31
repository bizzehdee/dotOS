using System;
using DotKernel.Hal.Contracts;
using DotOS.Abi;

namespace DotKernel.Hal.X64
{
    // Idle states and the CPU's own choice of its speed (#102).
    internal sealed unsafe partial class X64Cpu
    {
        private const uint LeafMwait = 5;
        private const uint LeafPower = 6;
        private const uint LeafExtendedPower = 0x8000_0007;
        private const uint LeafExtendedSizes = 0x8000_0008;
        private const uint LeafExtendedMax = 0x8000_0000;

        private const uint HasMonitor = 1U << 3;             // leaf 1, ECX
        private const uint IsVirtual = 1U << 31;             // leaf 1, ECX: set by hypervisors, never by a CPU
        private const uint TimerRunsOn = 1U << 2;            // leaf 6, EAX: ARAT
        private const uint HasHwp = 1U << 7;                 // leaf 6, EAX
        private const uint CounterRunsOn = 1U << 8;          // leaf 0x80000007, EDX: invariant TSC
        private const uint HasCppc = 1U << 27;               // leaf 0x80000008, EBX

        // Intel SDM Vol. 3B, "HWP Programming Interfaces".
        private const uint MsrHwpEnable = 0x770;
        private const uint MsrHwpCapabilities = 0x771;
        private const uint MsrHwpRequest = 0x774;

        private const uint MsrCppcCapabilities = 0xC001_02B0;
        private const uint MsrCppcEnable = 0xC001_02B1;
        private const uint MsrCppcRequest = 0xC001_02B3;

        private static SpeedControl s_speedControl;

        private enum SpeedControl
        {
            NotLookedAt,
            Firmware,
            Hwp,
            Cppc,
        }

        public static string PlainWaitName => "hlt";

        public static string DeepWaitName => "mwait";

        public static string SpeedControlName => s_speedControl switch
        {
            SpeedControl.Hwp => "the CPU (HWP)",
            SpeedControl.Cppc => "the CPU (CPPC)",
            _ => "the firmware",
        };

        // Under a hypervisor hlt gives the CPU back, and mwait may well not: QEMU's emulator spins on it.
        public static int FindIdleStates(PlatformAccess* platform, bool isForced, Span<IdleState> states)
        {
            var features = Leaf(1).Ecx;
            var max = Leaf(0).Eax;
            if ((features & HasMonitor) == 0 || max < LeafMwait)
                return 0;
            if (isForced)
            {
                states[0] = new IdleState(0, 0);
                return 1;
            }

            // In a deep state the local APIC's timer and the time stamp counter stop on CPUs that do not say otherwise.
            if ((features & IsVirtual) != 0 || max < LeafPower || (Leaf(LeafPower).Eax & TimerRunsOn) == 0
                || Leaf(LeafExtendedMax).Eax < LeafExtendedPower || (Leaf(LeafExtendedPower).Edx & CounterRunsOn) == 0)
                return 0;
            return MwaitStates.Read(Leaf(LeafMwait), states);
        }

        public static void ApplyPowerProfile(PowerProfile profile)
        {
            if (s_speedControl == SpeedControl.NotLookedAt)
                s_speedControl = FindSpeedControl();
            if (s_speedControl == SpeedControl.Hwp)
            {
                // The other registers exist only once this is on, and then it stays on.
                Instructions.WriteMsr(MsrHwpEnable, 1);
                Instructions.WriteMsr(MsrHwpRequest, X64Speed.HwpRequest(Instructions.ReadMsr(MsrHwpCapabilities), profile));
            }
            else if (s_speedControl == SpeedControl.Cppc)
            {
                Instructions.WriteMsr(MsrCppcEnable, 1);
                Instructions.WriteMsr(MsrCppcRequest, X64Speed.CppcRequest(Instructions.ReadMsr(MsrCppcCapabilities), profile));
            }
        }

        // A guest is not trusted to have the registers, whatever it is told: a missing one is a fault in the kernel.
        private static SpeedControl FindSpeedControl()
        {
            if ((Leaf(1).Ecx & IsVirtual) != 0)
                return SpeedControl.Firmware;
            if (s_vendor == CpuVendor.Intel && Leaf(0).Eax >= LeafPower && (Leaf(LeafPower).Eax & HasHwp) != 0)
                return SpeedControl.Hwp;
            return s_vendor == CpuVendor.Amd && Leaf(LeafExtendedMax).Eax >= LeafExtendedSizes && (Leaf(LeafExtendedSizes).Ebx & HasCppc) != 0
                ? SpeedControl.Cppc : SpeedControl.Firmware;
        }

        private static CpuidResult Leaf(uint leaf)
        {
            CpuidResult result;
            Instructions.Cpuid(leaf, 0, &result);
            return result;
        }
    }
}
