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

    /// <summary>How firmware's code may reach a page (#63).</summary>
    internal enum FirmwarePage
    {
        Refused = 0,

        /// <summary>Registers: through an uncached mapping.</summary>
        Device = 1,

        /// <summary>Memory the firmware keeps, which the direct map holds, cached.</summary>
        Memory = 2,

        /// <summary>The same, but the ACPI tables: never written.</summary>
        ReadOnlyMemory = 3,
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
        private const ulong Framebuffer = 7;
        private const ulong ReservedMapped = 8;

        // What every architecture's page tables can point at.
        private const ulong PhysicalLimit = 1UL << 48;

        // The PCI registers firmware's code may write (#63): past the standard header, and in it the interrupt line's byte.
        private const ulong PciHeaderBytes = 0x40;
        private const ulong PciInterruptLine = 0x3C;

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
        // How a line is held (#65): these bits, then the number of holders.
        private const ulong LineShared = 1;
        private const ulong LineActiveLow = 2;
        private const ulong LineHolder = 4;

        /// <summary>The use of a line by its first holder.</summary>
        public static ulong LineUse(bool activeLow, bool shared) => LineHolder | (shared ? LineShared : 0) | (activeLow ? LineActiveLow : 0);

        /// <summary>One more holder, if both sides share the line and agree on its polarity: the controller has one setting for it.</summary>
        public static bool TryShareLine(ref ulong held, ulong asked)
        {
            const ulong way = LineShared | LineActiveLow;
            if ((held & LineShared) == 0 || (held & way) != (asked & way))
                return false;
            held += LineHolder;
            return true;
        }

        /// <summary>One holder fewer; false when that was the last.</summary>
        public static bool LeaveLine(ref ulong held)
        {
            held -= LineHolder;
            return held >= LineHolder;
        }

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

        /// <summary>
        /// Whether, and how, firmware's code may reach the page at <paramref name="page"/> (#63). Never RAM the system uses, a
        /// framebuffer, or a page that the kernel drives or a capability holds. Unlike a driver it may use ACPI NVS, which is
        /// the firmware's own.
        /// </summary>
        public static FirmwarePage ClassifyFirmware(ulong page, MemoryRange* map, int mapCount, MemoryRange* kernel, int kernelCount, MemoryRange* taken, int takenCount)
        {
            if (page % PageBytes != 0 || page >= PhysicalLimit || !IsFree(page, PageBytes, kernel, kernelCount) || !IsFree(page, PageBytes, taken, takenCount))
                return FirmwarePage.Refused;
            var verdict = FirmwarePage.Device;
            for (var i = 0; i < mapCount; i++)
            {
                if (!Overlaps(page, PageBytes, map[i].Base, map[i].Length))
                    continue;
                switch (map[i].Type)
                {
                    case Usable:
                    case BadMemory:
                    case BootloaderReclaimable:
                    case ExecutableAndModules:
                    case Framebuffer:
                        return FirmwarePage.Refused;
                    case AcpiReclaimable:
                        verdict = FirmwarePage.ReadOnlyMemory;
                        break;
                    case AcpiNvs:
                    case ReservedMapped:
                        if (verdict == FirmwarePage.Device)
                            verdict = FirmwarePage.Memory;
                        break;
                }
            }

            return verdict;
        }

        /// <summary>
        /// Whether firmware's code is kept from any of these x86 ports whoever holds them (#63), as ACPICA keeps it: legacy DMA,
        /// which could write any memory, the PICs and their edge/level registers, the PITs, the clock and its CMOS memory, and
        /// the PCI configuration ports, which would go round <see cref="MayWritePci"/>.
        /// </summary>
        public static bool IsProtectedPort(ulong first, ulong count) =>
            Overlaps(first, count, 0x00, 0x10) || Overlaps(first, count, 0x20, 2) || Overlaps(first, count, 0x40, 4)
            || Overlaps(first, count, 0x48, 4) || Overlaps(first, count, 0x70, 2) || Overlaps(first, count, 0x74, 3)
            || Overlaps(first, count, 0x81, 3) || Overlaps(first, count, 0x87, 1) || Overlaps(first, count, 0x89, 3)
            || Overlaps(first, count, 0x8F, 3) || Overlaps(first, count, 0x93, 2) || Overlaps(first, count, 0x96, 2)
            || Overlaps(first, count, 0xA0, 2) || Overlaps(first, count, 0xC0, 0x20) || Overlaps(first, count, 0x4D0, 2)
            || Overlaps(first, count, 0xCF8, 8);

        /// <summary>
        /// Whether firmware's code may write these bytes of a PCI function's configuration space (#63). Not the standard header:
        /// it says where the device is in memory and whether it may write there.
        /// </summary>
        public static bool MayWritePci(ulong register, ulong bytes) => register >= PciHeaderBytes || (register == PciInterruptLine && bytes == 1);

        // The global lock's word in the FACS (#66; ACPI 6.x, "Global Lock"): someone waits for it, and it is taken.
        private const uint LockPending = 1;
        private const uint LockOwned = 2;

        /// <summary>The word after an attempt to take the lock: taken, and marked as waited for if it was taken already.</summary>
        public static uint TakeLock(uint word, out bool taken)
        {
            taken = (word & LockOwned) == 0;
            return (word & ~LockPending) | LockOwned | (taken ? 0 : LockPending);
        }

        /// <summary>The word once the lock is given back; whether the other side waits for it.</summary>
        public static uint GiveLock(uint word, out bool isAwaited)
        {
            isAwaited = (word & LockPending) != 0;
            return word & ~(LockPending | LockOwned);
        }

        public static bool Overlaps(ulong a, ulong aLength, ulong b, ulong bLength) => a < b + bLength && b < a + aLength;
    }
}
