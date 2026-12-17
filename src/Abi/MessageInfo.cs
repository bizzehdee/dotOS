namespace DotKernel.Abi
{
    /// <summary>
    /// A message's info word (#35): bits 0-7 the word count (0-132: the first 4 in registers, the rest in the IPC buffer),
    /// bits 8-10 the capability count (0-4, in the buffer), bits 16-63 a label the protocol defines. Shared by the kernel
    /// and user images.
    /// </summary>
    internal static class MessageInfo
    {
        public const int RegisterWords = 4;
        public const int MaxWords = RegisterWords + IpcBuffer.BufferWords;
        public const int LabelShift = 16;

        public static ulong Make(ulong label, int words, int capabilities) =>
            (label << LabelShift) | ((ulong)capabilities << 8) | (uint)words;

        public static int Words(ulong info) => (int)(info & 0xFF);

        public static int Capabilities(ulong info) => (int)((info >> 8) & 0x7);

        public static ulong Label(ulong info) => info >> LabelShift;

        /// <summary>Whether the counts are in range and bits 11-15 clear.</summary>
        public static bool IsValid(ulong info) =>
            Words(info) <= MaxWords && Capabilities(info) <= IpcBuffer.MaxCapabilities && (info & 0xF800) == 0;
    }
}
