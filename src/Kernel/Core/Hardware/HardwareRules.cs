namespace DotKernel.Core.Hardware
{
    /// <summary>A physical range and what the firmware memory map says it is (Limine's entry types).</summary>
    internal struct MemoryRange
    {
        public ulong Base;
        public ulong Length;
        public ulong Type;
    }

    /// <summary>What may be carved as an MMIO region (#54).</summary>
    internal enum MmioVerdict
    {
        Allowed = 0,
        ReadOnly = 1,
        Refused = 2,
    }

    /// <summary>
    /// The rules for carving hardware from the root (#54). MMIO: never usable RAM, bootloader or kernel memory, ACPI NVS
    /// or bad memory; ACPI-reclaimable memory read-only; framebuffers, reserved and unlisted addresses allowed; and never
    /// a range the kernel drives itself or another live region overlaps. Port ranges and IRQ lines: never one the kernel
    /// uses or another live object holds. Pure: compiled into the kernel and tests/Host.
    /// </summary>
    internal static unsafe class HardwareRules
    {
        // Limine's memory map types (Hal/Common/Limine/MemoryMapEntryType).
        private const ulong Usable = 0;
        private const ulong AcpiReclaimable = 2;
        private const ulong AcpiNvs = 3;
        private const ulong BadMemory = 4;
        private const ulong BootloaderReclaimable = 5;
        private const ulong ExecutableAndModules = 6;

        public const ulong PageBytes = 4096;

        /// <summary>Whether [base, base + bytes) may be carved, given the memory map and the ranges already taken.</summary>
        public static MmioVerdict Classify(ulong physicalBase, ulong bytes, MemoryRange* map, int mapCount, MemoryRange* taken, int takenCount)
        {
            if (bytes == 0 || physicalBase % PageBytes != 0 || bytes % PageBytes != 0 || physicalBase + bytes < physicalBase)
                return MmioVerdict.Refused;
            for (var i = 0; i < takenCount; i++)
            {
                if (Overlaps(physicalBase, bytes, taken[i].Base, taken[i].Length))
                    return MmioVerdict.Refused;
            }

            var verdict = MmioVerdict.Allowed;
            for (var i = 0; i < mapCount; i++)
            {
                if (!Overlaps(physicalBase, bytes, map[i].Base, map[i].Length))
                    continue;
                switch (map[i].Type)
                {
                    case Usable:
                    case AcpiNvs:
                    case BadMemory:
                    case BootloaderReclaimable:
                    case ExecutableAndModules:
                        return MmioVerdict.Refused;
                    case AcpiReclaimable:
                        verdict = MmioVerdict.ReadOnly;
                        break;
                }
            }

            return verdict;
        }

        /// <summary>Whether a range of <paramref name="count"/> numbers from <paramref name="first"/> (ports, lines) is free of every taken one.</summary>
        public static bool IsFree(ulong first, ulong count, MemoryRange* taken, int takenCount)
        {
            if (count == 0 || first + count < first)
                return false;
            for (var i = 0; i < takenCount; i++)
            {
                if (Overlaps(first, count, taken[i].Base, taken[i].Length))
                    return false;
            }

            return true;
        }

        public static bool Overlaps(ulong a, ulong aLength, ulong b, ulong bLength) => a < b + bLength && b < a + aLength;
    }
}
