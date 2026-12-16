namespace DotKernel.Core.Debug
{
    // A function symbol: its name (not NUL-terminated here) and the code it covers.
    internal readonly unsafe struct ElfSymbol
    {
        public ElfSymbol(byte* name, int nameLength, ulong value, ulong size)
        {
            Name = name;
            NameLength = nameLength;
            Value = value;
            Size = size;
        }

        public byte* Name { get; }

        public int NameLength { get; }

        public ulong Value { get; }

        public ulong Size { get; }
    }
}
