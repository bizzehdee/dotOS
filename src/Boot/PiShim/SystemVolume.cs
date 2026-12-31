namespace DotOS.Boot.PiShim
{
    /// <summary>
    /// Which volume the system is on (#133). The card that the firmware starts from has no GPT and need not have the system either, so the command line names the
    /// partition: <c>dk.system=</c> and its unique GUID, as partitioning tools print it. Limine finds out by itself.
    /// </summary>
    internal static unsafe class SystemVolume
    {
        private const string Option = "dk.system=";
        private const int GuidBytes = 16;
        private const int GuidCharacters = 36;

        // The text's bytes in the order of the disk's: the first three groups are little-endian there (UEFI Specification, appendix A).
        private const string DiskOrder = "\u0003\u0002\u0001\u0000\u0005\u0004\u0007\u0006\u0008\u0009\u000A\u000B\u000C\u000D\u000E\u000F";

        /// <summary>Writes the GUID as it is on a disk; false, with nothing written, when the text has none or a damaged one.</summary>
        /// <param name="length">Of the text, with the 0 at its end.</param>
        public static bool TryRead(byte* text, uint length, byte* guid)
        {
            for (var at = 0u; at + (uint)Option.Length + GuidCharacters < length; at++)
            {
                var isStart = at == 0 || text[at - 1] == ' ';
                var end = text[at + (uint)Option.Length + GuidCharacters];
                if (isStart && Matches(text + at) && end is (0 or (byte)' '))
                    return TryParse(text + at + Option.Length, guid);
            }

            return false;
        }

        private static bool Matches(byte* text)
        {
            for (var i = 0; i < Option.Length; i++)
            {
                if (text[i] != Option[i])
                    return false;
            }

            return true;
        }

        private static bool TryParse(byte* text, byte* guid)
        {
            // Once to check, and once to write.
            for (var isWriting = 0; isWriting < 2; isWriting++)
            {
                var at = 0;
                for (var i = 0; i < GuidBytes; i++)
                {
                    if (i is (4 or 6 or 8 or 10) && text[at++] != '-')
                        return false;
                    var high = Digit(text[at++]);
                    var low = Digit(text[at++]);
                    if (high < 0 || low < 0)
                        return false;
                    if (isWriting == 1)
                        guid[DiskOrder[i]] = (byte)(high << 4 | low);
                }
            }

            return true;
        }

        private static int Digit(byte character) => character switch
        {
            >= (byte)'0' and <= (byte)'9' => character - '0',
            >= (byte)'a' and <= (byte)'f' => character - 'a' + 10,
            >= (byte)'A' and <= (byte)'F' => character - 'A' + 10,
            _ => -1,
        };
    }
}
