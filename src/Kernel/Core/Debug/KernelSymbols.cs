using DotKernel.Hal.Limine;

namespace DotKernel.Core.Debug
{
    // The kernel's own ELF symbol table, read from the file Limine reports, for naming code addresses.
    internal static unsafe class KernelSymbols
    {
        private static ElfSymbolTable s_table;
        private static bool s_available;

        public static void Load(ExecutableFileResponse* response)
        {
            var file = response == null ? null : response->ExecutableFile;
            s_available = file != null && ElfSymbolTable.TryOpen(file->Address, file->Size, out s_table);
            if (!s_available)
                KernelLog.WriteLine("kernel symbols: unavailable");
        }

        public static bool TryFind(ulong address, out ElfSymbol symbol)
        {
            symbol = default;
            return s_available && s_table.TryFind(address, out symbol);
        }
    }
}
