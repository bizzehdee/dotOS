namespace DotKernel.User.Runtime
{
    /// <summary>The kernel's debug log, for programs (#30): safe to call from safe code.</summary>
    public static unsafe class Debug
    {
        private const int Capacity = 512;

        /// <summary>Logs <paramref name="length"/> bytes from <paramref name="text"/> as one line (#32).</summary>
        internal static void Print(byte* text, int length) => Syscalls.DebugPrint(text, (ulong)(length < Capacity ? length : Capacity));

        /// <summary>
        /// Logs <paramref name="text"/> as one line under the thread's name. Characters outside printable ASCII show as
        /// '?'; text beyond 512 characters is cut.
        /// </summary>
        public static void Print(string text)
        {
            var length = text.Length < Capacity ? text.Length : Capacity;
            var buffer = stackalloc byte[Capacity];
            for (var i = 0; i < length; i++)
                buffer[i] = text[i] < 0x80 ? (byte)text[i] : (byte)'?';
            Syscalls.DebugPrint(buffer, (ulong)length);
        }
    }
}
