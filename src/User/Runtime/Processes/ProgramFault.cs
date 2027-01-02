#nullable enable

namespace DotOS.Processes
{
    /// <summary>
    /// How a program ended, as a crash report says it (#60, #206). A place in the program is given from its beginning, with the build that it is in: with that
    /// <c>dk symbolize</c> finds the method and line, and nobody learns where the program was. Pure: tested on the host.
    /// </summary>
    internal static class ProgramFault
    {
        /// <summary>A note with a hash of the linked program, from <c>ld.lld --build-id</c>.</summary>
        public const string BuildOwner = "GNU";

        public const uint BuildType = 3;
        public const int MaxBuildBytes = 20;

        private const byte Faulted = 2;
        private const byte Killed = 3;
        private const string Digits = "0123456789abcdef";

        /// <param name="end"><c>ProcessExitRecord</c>'s: 1 exited, 2 a fault killed it, 3 killed.</param>
        /// <param name="address">What it touched, if it did: 0 is what an access through null does.</param>
        /// <param name="load">Where the program was, and how long it is.</param>
        /// <param name="build">Empty when it does not say.</param>
        public static string Describe(byte end, string trap, ulong pc, ulong? address, ulong load, ulong bytes, string build)
        {
            if (end != Faulted)
                return end == Killed ? "killed" : "exited";
            var text = trap + " at " + Place(pc, load, bytes);
            if (pc - load < bytes)
                text += " of build " + (build.Length != 0 ? build : "unknown");
            return address is { } touched ? text + ", address " + Place(touched, load, bytes) : text;
        }

        public static string Hex(System.ReadOnlySpan<byte> bytes)
        {
            var text = new char[2 * bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
            {
                text[2 * i] = Digits[bytes[i] >> 4];
                text[2 * i + 1] = Digits[bytes[i] & 0xF];
            }

            return new string(text);
        }

        // What is not in the program, as after a jump to nowhere or an access through null, is given as it is.
        private static string Place(ulong address, ulong load, ulong bytes) => address - load < bytes ? "+0x" + Hex(address - load) : "0x" + Hex(address);

        private static string Hex(ulong value)
        {
            var count = 1;
            while (count < 16 && value >> (4 * count) != 0)
                count++;
            var text = new char[count];
            for (var i = count - 1; i >= 0; i--, value >>= 4)
                text[i] = Digits[(int)(value & 0xF)];
            return new string(text);
        }
    }
}
