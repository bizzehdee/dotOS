using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Boot
{
    // The firmware's description of the machine, kept from Limine's answers before its memory is
    // reclaimed: the RSDP's physical address and the memory-map ranges that may hold ACPI tables, and a
    // copy of the device tree, which Limine keeps in bootloader-reclaimable memory. From
    // base revision 4 Limine puts every table in an ACPI reclaimable, ACPI NVS or reserved-mapped range
    // (.learnings/limine-rsdp-is-virtual-from-revision-4.md), all of which the direct map covers.
    internal static unsafe class FirmwareTables
    {
        private const int MaxAcpiRanges = 16;
        // edk2's arm64 blob claims 1 MiB + 4 KiB, almost all of it free space
        // (.learnings/edk2-device-tree-is-padded.md): the bound guards against garbage, not size.
        private const uint MaxDeviceTreeSize = 16 * 1024 * 1024;

        private static ulong s_rsdp;
        private static AcpiRangeStorage s_ranges;
        private static int s_rangeCount;
        private static byte* s_deviceTree;
        private static uint s_deviceTreeSize;

        public static bool HasAcpi => s_rsdp != 0;

        // Before PhysicalMemory.ReclaimBootloaderMemory: the responses live in bootloader memory.
        public static void Capture(Requests* requests)
        {
            CaptureDeviceTree(requests->Dtb.Response);
            Hardware.HardwareRegistry.CaptureMemoryMap(requests->MemoryMap.Response);     // what may be carved (#54)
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

        /// <summary>The kernel's own copy of the device tree blob, for a user-mode copy of it (#52).</summary>
        public static bool TryGetDeviceTreeCopy(out byte* blob, out ulong size)
        {
            blob = s_deviceTree;
            size = s_deviceTreeSize;
            return blob != null;
        }

        public static bool TryOpenDeviceTree(out FlattenedDeviceTree tree)
        {
            tree = default;
            return s_deviceTree != null && FlattenedDeviceTree.TryOpen(s_deviceTree, s_deviceTreeSize, out tree);
        }

        public static void WriteReport()
        {
            KernelLog.Write("device tree: ");
            if (s_deviceTree == null)
            {
                KernelLog.WriteLine("none");
            }
            else
            {
                KernelLog.WriteDecimal(s_deviceTreeSize);
                KernelLog.WriteLine(" bytes");
            }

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

        // A blob that does not open is not kept. Only the bytes up to the end of its last block are
        // copied, and the copy's totalsize says so.
        private static void CaptureDeviceTree(DtbResponse* response)
        {
            if (response == null || !FlattenedDeviceTree.TryOpen(response->Blob, MaxDeviceTreeSize, out var tree))
                return;

            var size = tree.UsedSize;
            var frames = (size + PhysAddr.FrameSize - 1) / PhysAddr.FrameSize;
            var copy = (byte*)PhysicalMemory.Map(PhysicalMemory.AllocateContiguous(frames, 1));
            for (uint i = 0; i < size; i++)
                copy[i] = response->Blob[i];
            FlattenedDeviceTree.SetTotalSize(copy, size);
            s_deviceTree = copy;
            s_deviceTreeSize = size;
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
