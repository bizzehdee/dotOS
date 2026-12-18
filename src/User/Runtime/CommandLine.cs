namespace DotKernel.User.Runtime
{
    /// <summary>
    /// Splits the kernel's argument string into C's argc and argv (#42), for ILC's <c>__managed__Main</c>: runs of spaces
    /// separate arguments, argv[0] is an empty string standing for the program, and argv[argc] is null. Pure: compiled
    /// into the user runtime and into tests/Host.
    /// </summary>
    internal static unsafe class CommandLine
    {
        /// <summary>
        /// Copies <paramref name="length"/> bytes of <paramref name="text"/> into <paramref name="strings"/> (which needs
        /// <paramref name="length"/> + 2 bytes) as NUL-terminated arguments, and points <paramref name="argv"/> (which
        /// needs <paramref name="length"/> / 2 + 3 entries) at them. Returns argc.
        /// </summary>
        public static int Split(byte* text, int length, byte* strings, byte** argv)
        {
            var argc = 0;
            var at = 0;
            strings[at] = 0;
            argv[argc++] = strings + at++;
            var i = 0;
            while (i < length)
            {
                if (text[i] == (byte)' ')
                {
                    i++;
                    continue;
                }

                argv[argc++] = strings + at;
                while (i < length && text[i] != (byte)' ')
                    strings[at++] = text[i++];
                strings[at++] = 0;
            }

            argv[argc] = null;
            return argc;
        }

        /// <summary>The argv entries <see cref="Split"/> needs for <paramref name="length"/> bytes, its null included.</summary>
        public static int ArgvCapacity(int length) => length / 2 + 3;
    }
}
