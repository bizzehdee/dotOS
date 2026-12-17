using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Boot
{
    // The firmware's description of the machine, kept from Limine's answers before its memory is
    // reclaimed: the RSDP's physical address and the memory-map ranges that may hold ACPI tables. From
    // base revision 4 Limine puts every table in an ACPI reclaimable, ACPI NVS or reserved-mapped range
    // (.learnings/limine-rsdp-is-virtual-from-revision-4.md), all of which the direct map covers.
    internal static unsafe class FirmwareTables
    {
        private const int MaxAcpiRanges = 16;

        private static ulong s_rsdp;
        private static AcpiRangeStorage s_ranges;
        private static int s_rangeCount;

        public static bool HasAcpi => s_rsdp != 0;

        // Before PhysicalMemory.ReclaimBootloaderMemory: the responses live in bootloader memory.
        public static void Capture(Requests* requests)
        {
            var rsdp = requests->Rsdp.Response;
            var map = requests->MemoryMap.Response;
            if (rsdp == null || rsdp->Address == 0 || map == null)
                return;

            s_rsdp = rsdp->Address - PhysicalMemory.DirectMapOffset;
            fixed (AcpiRangeStorage* storage = &s_ranges)
            {
                var ranges = storage->Values;
                for (ulong i = 0; i < map->EntryCount; i++)
                {
                    var entry = map->Entries[i];
                    if (entry == null || entry->Length == 0 || !MayHoldAcpiTables(entry->Type))
                        continue;

                    // Limine sorts entries by base; merging neighbours lets a table cross from one to the next.
                    if (s_rangeCount > 0 && ranges[2 * (s_rangeCount - 1)] + ranges[2 * (s_rangeCount - 1) + 1] == entry->Base)
                    {
                        ranges[2 * (s_rangeCount - 1) + 1] += entry->Length;
                    }
                    else if (s_rangeCount < MaxAcpiRanges)
                    {
                        ranges[2 * s_rangeCount] = entry->Base;
                        ranges[2 * s_rangeCount + 1] = entry->Length;
                        s_rangeCount++;
                    }
                }
            }
        }

        public static bool TryOpenAcpi(out AcpiTables tables, out AcpiOpenFailure failure)
        {
            tables = default;
            failure = AcpiOpenFailure.RsdpUnreadable;
            if (s_rsdp == 0)
                return false;

            fixed (AcpiRangeStorage* storage = &s_ranges)
            {
                var window = new PhysicalWindow(PhysicalMemory.DirectMapOffset, storage->Values, s_rangeCount);
                return AcpiTables.TryOpen(window, s_rsdp, out tables, out failure);
            }
        }

        public static void WriteReport()
        {
            KernelLog.Write("ACPI: ");
            if (!HasAcpi)
            {
                KernelLog.WriteLine("none");
                return;
            }

            if (!TryOpenAcpi(out var tables, out var failure))
            {
                KernelLog.Write("unusable, ");
                KernelLog.WriteLine(FailureName(failure));
                return;
            }

            KernelLog.Write("RSDP revision ");
            KernelLog.WriteDecimal(tables.RsdpRevision);
            KernelLog.Write(tables.Extended ? ", XSDT with " : ", RSDT with ");
            KernelLog.WriteDecimal((ulong)tables.TableCount);
            KernelLog.WriteLine(" tables");
        }

        private static bool MayHoldAcpiTables(MemoryMapEntryType type) => type switch
        {
            MemoryMapEntryType.AcpiReclaimable => true,
            MemoryMapEntryType.AcpiNvs => true,
            MemoryMapEntryType.ReservedMapped => true,
            _ => false,
        };

        private static string FailureName(AcpiOpenFailure failure) => failure switch
        {
            AcpiOpenFailure.RsdpUnreadable => "RSDP outside ACPI memory",
            AcpiOpenFailure.RsdpInvalid => "bad RSDP",
            AcpiOpenFailure.RootUnreadable => "root table outside ACPI memory",
            _ => "bad root table",
        };

        private struct AcpiRangeStorage
        {
            public fixed ulong Values[2 * MaxAcpiRanges];
        }
    }
}
