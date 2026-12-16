using DotKernel.Core.Debug;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Boot
{
    // Prints Limine's memory map, one entry per line, and the total usable RAM.
    internal static unsafe class MemoryMapReport
    {
        public static void Write(MemoryMapResponse* response)
        {
            if (response == null)
            {
                KernelLog.WriteLine("memory map: not provided");
                return;
            }

            KernelLog.Write("memory map: ");
            KernelLog.WriteDecimal(response->EntryCount);
            KernelLog.WriteLine(" entries");

            ulong usable = 0;
            for (ulong i = 0; i < response->EntryCount; i++)
            {
                var entry = response->Entries[i];
                KernelLog.Write("  ");
                KernelLog.WriteHex(entry->Base, 16);
                KernelLog.Write("-");
                KernelLog.WriteHex(entry->Base + entry->Length - 1, 16);
                KernelLog.Write(" ");
                KernelLog.WriteSize(entry->Length);
                KernelLog.Write(" ");
                KernelLog.WriteLine(TypeName(entry->Type));
                if (entry->Type == MemoryMapEntryType.Usable)
                    usable += entry->Length;
            }

            KernelLog.Write("usable memory: ");
            KernelLog.WriteSize(usable);
            KernelLog.WriteLine();
        }

        private static string TypeName(MemoryMapEntryType type) => type switch
        {
            MemoryMapEntryType.Usable => "usable",
            MemoryMapEntryType.Reserved => "reserved",
            MemoryMapEntryType.AcpiReclaimable => "acpi reclaimable",
            MemoryMapEntryType.AcpiNvs => "acpi nvs",
            MemoryMapEntryType.BadMemory => "bad memory",
            MemoryMapEntryType.BootloaderReclaimable => "bootloader reclaimable",
            MemoryMapEntryType.ExecutableAndModules => "executable and modules",
            MemoryMapEntryType.Framebuffer => "framebuffer",
            MemoryMapEntryType.ReservedMapped => "reserved mapped",
            _ => "unknown type",
        };
    }
}
