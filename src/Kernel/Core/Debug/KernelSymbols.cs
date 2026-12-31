using DotKernel.Core.Mm;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Debug
{
    // The kernel's own ELF symbol table, read from the file Limine reports, for naming code addresses.
    // Limine keeps that file in bootloader-reclaimable memory, so before the kernel reclaims it the file
    // is copied into frames the kernel owns (KeepAcrossReclaim).
    internal static unsafe class KernelSymbols
    {
        private static ElfSymbolTable s_table;
        private static bool s_available;
        private static byte* s_image;
        private static ulong s_size;

        // How far the kernel is above the addresses in the table (#105).
        public static ulong Slide { get; private set; }

        public static void Load(ExecutableFileResponse* response, ulong slide)
        {
            Slide = slide;
            var file = response == null ? null : response->ExecutableFile;
            if (file != null)
            {
                s_image = file->Address;
                s_size = file->Size;
            }

            Open();
        }

        // Copies the file out of bootloader memory and reopens the table over the copy. Called once, just
        // before PhysicalMemory.ReclaimBootloaderMemory.
        public static void KeepAcrossReclaim()
        {
            if (!s_available)
                return;

            var frames = (s_size + PhysAddr.FrameSize - 1) / PhysAddr.FrameSize;
            var copy = (byte*)PhysicalMemory.Map(PhysicalMemory.AllocateContiguous(frames, 1));
            for (ulong i = 0; i < s_size; i++)
                copy[i] = s_image[i];
            s_image = copy;
            Open();
        }

        public static bool TryFind(ulong address, out ElfSymbol symbol)
        {
            symbol = default;
            if (!s_available || !s_table.TryFind(address - Slide, out symbol))
                return false;
            symbol = symbol.MovedBy(Slide);
            return true;
        }

        public static bool TryFindData(ulong address, out ElfSymbol symbol)
        {
            symbol = default;
            if (!s_available || !s_table.TryFindData(address - Slide, out symbol))
                return false;
            symbol = symbol.MovedBy(Slide);
            return true;
        }

        private static void Open()
        {
            s_available = s_image != null && ElfSymbolTable.TryOpen(s_image, s_size, out s_table);
            if (!s_available)
                KernelLog.WriteLine("kernel symbols: unavailable");
        }
    }
}
