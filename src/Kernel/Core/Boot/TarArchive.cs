namespace DotKernel.Core.Boot
{
    /// <summary>
    /// Reads the POSIX ustar archive the initrd is (#30; POSIX.1-2008, pax "ustar Interchange Format"). Strict: every
    /// header it passes must carry the ustar magic and version, a correct checksum and well-formed octal fields, and
    /// every member must lie inside the archive, or the search fails. The archive ends at a block of zeros. Pure:
    /// compiled into the kernel and into tests/Host.
    /// </summary>
    internal static unsafe class TarArchive
    {
        public const ulong BlockBytes = 512;

        private const int NameOffset = 0;
        private const int NameBytes = 100;
        private const int SizeOffset = 124;
        private const int SizeBytes = 12;
        private const int ChecksumOffset = 148;
        private const int ChecksumBytes = 8;
        private const int TypeOffset = 156;
        private const int MagicOffset = 257;
        private const int PrefixOffset = 345;

        /// <summary>
        /// Finds the regular file called exactly <paramref name="name"/> (no directory prefix). False when it is absent
        /// or the archive is malformed before it.
        /// </summary>
        public static bool TryFind(byte* archive, ulong length, string name, out byte* data, out ulong size)
        {
            data = null;
            size = 0;
            ulong offset = 0;
            while (offset <= length && length - offset >= BlockBytes)
            {
                var header = archive + offset;
                if (IsZeroBlock(header))
                    return false;
                if (!IsValidHeader(header) || !TryReadOctal(header + SizeOffset, SizeBytes, out var memberSize))
                    return false;

                var blocks = memberSize / BlockBytes + (memberSize % BlockBytes != 0 ? 1UL : 0);
                var available = (length - offset - BlockBytes) / BlockBytes;
                if (blocks > available)
                    return false;

                var type = header[TypeOffset];
                if ((type == (byte)'0' || type == 0) && header[PrefixOffset] == 0 && NameIs(header, name))
                {
                    data = header + BlockBytes;
                    size = memberSize;
                    return true;
                }

                offset += BlockBytes + blocks * BlockBytes;
            }

            return false;
        }

        /// <summary>
        /// The regular file whose header is at or after <paramref name="offset"/> (#51: walking every member), with its name
        /// (no directory prefix), data and size; <paramref name="offset"/> then points past it. False at the archive's end, or
        /// where it is malformed. Members with a ustar prefix are skipped, as <see cref="TryFind"/> skips them.
        /// </summary>
        [KernelAllocates]
        public static bool TryNext(byte* archive, ulong length, ref ulong offset, out string name, out byte* data, out ulong size)
        {
            name = string.Empty;
            data = null;
            size = 0;
            while (offset <= length && length - offset >= BlockBytes)
            {
                var header = archive + offset;
                if (IsZeroBlock(header) || !IsValidHeader(header) || !TryReadOctal(header + SizeOffset, SizeBytes, out var memberSize))
                    return false;
                var blocks = memberSize / BlockBytes + (memberSize % BlockBytes != 0 ? 1UL : 0);
                if (blocks > (length - offset - BlockBytes) / BlockBytes)
                    return false;
                offset += BlockBytes + blocks * BlockBytes;
                var type = header[TypeOffset];
                if ((type == (byte)'0' || type == 0) && header[PrefixOffset] == 0)
                {
                    var nameLength = 0;
                    while (nameLength < NameBytes && header[NameOffset + nameLength] != 0)
                        nameLength++;
                    var chars = new char[nameLength];
                    for (var i = 0; i < nameLength; i++)
                        chars[i] = (char)header[NameOffset + i];
                    name = new string(chars);
                    data = header + BlockBytes;
                    size = memberSize;
                    return true;
                }
            }

            return false;
        }

        private static bool IsValidHeader(byte* header)
        {
            // "ustar\0" then version "00".
            if (header[MagicOffset] != 'u' || header[MagicOffset + 1] != 's' || header[MagicOffset + 2] != 't'
                || header[MagicOffset + 3] != 'a' || header[MagicOffset + 4] != 'r' || header[MagicOffset + 5] != 0
                || header[MagicOffset + 6] != '0' || header[MagicOffset + 7] != '0')
                return false;
            if (!TryReadOctal(header + ChecksumOffset, ChecksumBytes, out var recorded))
                return false;

            // The sum of the header's bytes with the checksum field read as eight spaces.
            ulong sum = 0;
            for (var i = 0; i < (int)BlockBytes; i++)
                sum += i >= ChecksumOffset && i < ChecksumOffset + ChecksumBytes ? (ulong)' ' : header[i];
            if (sum != recorded)
                return false;

            // ustar allows a name to fill its whole field without a terminator; an empty one is not a member.
            return header[NameOffset] != 0;
        }

        // Octal digits, optionally led by spaces, ended by NUL or space; at least one digit.
        private static bool TryReadOctal(byte* field, int bytes, out ulong value)
        {
            value = 0;
            var i = 0;
            while (i < bytes && field[i] == ' ')
                i++;
            var digits = 0;
            for (; i < bytes && field[i] >= '0' && field[i] <= '7'; i++)
            {
                if (value >> 61 != 0)
                    return false;
                value = value * 8 + (ulong)(field[i] - '0');
                digits++;
            }

            return digits != 0 && (i == bytes || field[i] == 0 || field[i] == ' ');
        }

        private static bool NameIs(byte* header, string name)
        {
            if (name.Length > NameBytes)
                return false;
            for (var i = 0; i < name.Length; i++)
            {
                if (header[NameOffset + i] != name[i])
                    return false;
            }

            return name.Length == NameBytes || header[NameOffset + name.Length] == 0;
        }

        private static bool IsZeroBlock(byte* block)
        {
            for (var i = 0; i < (int)BlockBytes; i++)
            {
                if (block[i] != 0)
                    return false;
            }

            return true;
        }
    }
}
