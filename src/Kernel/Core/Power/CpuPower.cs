using System;
using System.Threading;
using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Smp;
using DotKernel.Hal.Contracts;
using DotOS.Abi;

namespace DotKernel.Core.Power
{
    /// <summary>
    /// What CPUs do to save power (#102, plan §13): how deep one sleeps when it has nothing to run, and what the hardware that picks its speed is asked
    /// to prefer. Which profile holds is decided outside the kernel, by Power.
    /// </summary>
    internal static unsafe class CpuPower
    {
        private const int MaxStates = 8;

        private static IdleState[] s_states;
        private static int s_count;
        private static int s_profile = (int)PowerProfile.Balanced;
        private static long s_deepSleeps;

        /// <summary>How often any CPU slept deeper than at a plain wait, for tests.</summary>
        public static long DeepSleeps => HalCpu.LoadAcquire(ref s_deepSleeps);

        public static int StateCount => HalCpu.LoadAcquire(ref s_count);

        /// <summary>On the boot CPU, before the others start.</summary>
        [KernelAllocates]
        public static void Initialise()
        {
            s_states = new IdleState[MaxStates];
            FindStates(isForced: false);
            HalCpu.ApplyPowerProfile(PowerProfile.Balanced);
            KernelLog.Write("power: idle CPUs wait by ");
            KernelLog.Write(HalCpu.PlainWaitName);
            if (s_count != 0)
            {
                KernelLog.Write(", or by ");
                KernelLog.Write(HalCpu.DeepWaitName);
                KernelLog.Write(" in one of ");
                KernelLog.WriteDecimal((ulong)s_count);
                KernelLog.Write(" deeper states");
            }

            KernelLog.Write("; speed by ");
            KernelLog.WriteLine(HalCpu.SpeedControlName);
        }

        /// <param name="isForced">For tests: also states that save nothing on this machine, so that the way into them is used.</param>
        public static void FindStates(bool isForced)
        {
            Volatile.Write(ref s_count, 0);
            var found = HalCpu.FindIdleStates(InterruptStartup.Platform, isForced, s_states);
            Volatile.Write(ref s_count, found);
        }

        /// <summary>For all CPUs. Those that are off now are told when they come back.</summary>
        public static void Use(PowerProfile profile)
        {
            Interlocked.Exchange(ref s_profile, (int)profile);
            var state = HalCpu.SaveAndDisableInterrupts();
            ApplyHere();
            for (var i = 0; i < Cpus.Count; i++)
            {
                if (i != Cpus.CurrentIndex && Cpus.IsOnline(i))
                    Ipi.Send(i, IpiReason.PowerProfile);
            }

            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>On a CPU that starts, or was told of a new profile; interrupts masked.</summary>
        public static void ApplyHere() => HalCpu.ApplyPowerProfile((PowerProfile)HalCpu.LoadAcquire(ref s_profile));

        /// <summary>By an idle thread, interrupts masked, as <see cref="IHalCpu.WaitForInterrupt"/>.</summary>
        /// <param name="expected">As for <see cref="IdlePolicy.Choose"/>.</param>
        public static void Wait(long expected)
        {
            var count = HalCpu.LoadAcquire(ref s_count);
            var chosen = count == 0 ? IdlePolicy.Shallowest : IdlePolicy.Choose(s_states.AsSpan(0, count), expected, (PowerProfile)HalCpu.LoadAcquire(ref s_profile));
            if (chosen == IdlePolicy.Shallowest)
            {
                HalCpu.WaitForInterrupt();
                return;
            }

            Interlocked.Add(ref s_deepSleeps, 1);
            HalCpu.WaitForInterrupt(s_states[chosen]);
        }
    }
}
