using System;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.DeviceTree
{
    /// <summary>
    /// The idle states that a device tree gives for a CPU (#102; Devicetree binding <c>cpu/idle-states.yaml</c>), without those that lose the CPU's
    /// registers or stop its timer: the kernel has no way back from the former in an idle thread, and nothing to wake it from the latter.
    /// </summary>
    internal static class IdleStateReader
    {
        public const string PsciParameter = "arm,psci-suspend-param";
        public const string SbiParameter = "riscv,sbi-suspend-param";

        // PSCI's StateType, in either of its two formats. In the other format the bit is part of a number, and the state is left out for nothing.
        public const uint PsciLosesRegisters = 1U << 16 | 1U << 30;
        public const uint SbiLosesRegisters = 1U << 31;

        private const long NanosecondsPerMicrosecond = 1000;

        /// <summary>Writes them from the shallowest on, and returns how many.</summary>
        public static unsafe int Read(FlattenedDeviceTree tree, DeviceTreeNode cpu, string parameter, uint losesRegisters, Span<IdleState> states)
        {
            var count = 0;
            for (var i = 0; count < states.Length && tree.TryReadCell(cpu, "cpu-idle-states", i, out var phandle); i++)
            {
                if (!tree.TryFindByPhandle(phandle, out var node)
                    || tree.TryGetProperty(node, "local-timer-stop", out _, out _)
                    || !tree.TryReadCell(node, parameter, 0, out var argument) || (argument & losesRegisters) != 0
                    || !tree.TryReadCell(node, "min-residency-us", 0, out var microseconds))
                    continue;
                var state = new IdleState(argument, microseconds * NanosecondsPerMicrosecond);
                var at = count++;
                for (; at > 0 && states[at - 1].WorthwhileNanoseconds > state.WorthwhileNanoseconds; at--)
                    states[at] = states[at - 1];
                states[at] = state;
            }

            return count;
        }
    }
}
