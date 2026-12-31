#nullable enable
using System;

namespace DotOS.Drivers.Block.Nvme
{
    /// <summary>
    /// When a controller is to change its power state by itself (#234; NVMe 1.4 §5.21.1.12, §8.4.2), from what it says of its states. An entry for each
    /// state says into which one it goes from there, and after how long without a request.
    /// </summary>
    internal static class NvmePowerStates
    {
        public const int TableBytes = 256;

        // In the Identify Controller structure (figure 247).
        private const int CountAt = 263;
        private const int AttributesAt = 265;
        private const int DescriptorsAt = 2048;
        private const int DescriptorBytes = 32;
        private const int MaxStates = 32;

        private const uint TakesNoRequests = 1 << 25;
        private const int EntryBytes = 8;
        private const int StateShift = 3;
        private const int TimeShift = 8;
        private const ulong MostTime = 0xFF_FFFF;

        // A request waits that long at worst. Deeper states are also those in which some controllers were known to stay.
        private const ulong MostLatencyMicroseconds = 50_000;

        // Then the way in and out is a small part of the time, and of the energy.
        private const ulong IdleTimesLatency = 50;
        private const ulong MicrosecondsPerMillisecond = 1_000;

        /// <summary>The table to give it, or null when it has no such feature or no state that is worth it.</summary>
        /// <param name="controller">Its Identify Controller structure.</param>
        /// <param name="used">How many states are gone to.</param>
        public static byte[]? Plan(ReadOnlySpan<byte> controller, out int used)
        {
            used = 0;
            if ((controller[AttributesAt] & 1) == 0)
                return null;
            int last = controller[CountAt];
            last = last < MaxStates ? last : MaxStates - 1;
            var table = new byte[TableBytes];
            ulong next = 0;                                 // where the state before this one goes
            for (var state = last; state >= 0; state--)
            {
                WriteEntry(table, state, next);
                var descriptor = controller.Slice(DescriptorsAt + state * DescriptorBytes, DescriptorBytes);
                var latency = (ulong)Read(descriptor, 4) + Read(descriptor, 8);
                // 0 is that it does not say.
                if ((Read(descriptor, 0) & TakesNoRequests) == 0 || latency == 0 || latency > MostLatencyMicroseconds)
                    continue;
                var time = (latency * IdleTimesLatency + MicrosecondsPerMillisecond - 1) / MicrosecondsPerMillisecond;
                next = (time < MostTime ? time : MostTime) << TimeShift | (ulong)state << StateShift;
                used++;
            }

            return used == 0 ? null : table;
        }

        private static void WriteEntry(byte[] table, int state, ulong entry)
        {
            for (var i = 0; i < EntryBytes; i++)
                table[state * EntryBytes + i] = (byte)(entry >> 8 * i);
        }

        private static uint Read(ReadOnlySpan<byte> from, int at) => (uint)(from[at] | from[at + 1] << 8 | from[at + 2] << 16 | from[at + 3] << 24);
    }
}
