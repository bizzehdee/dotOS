#nullable enable
using System;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// IP addresses as people write them (#88), and as <see cref="INetwork"/> has them: two numbers, with IPv4 as ::ffff:a.b.c.d. IPv6 is written as RFC 5952
    /// says, and read in every way of RFC 4291 §2.2, but for a zone.
    /// </summary>
    public static class AddressText
    {
        private const ulong Mapped = 0xFFFF_0000_0000;
        private const int Groups = 8;

        public static bool IsV4(ulong high, ulong low) => high == 0 && low >> 32 == 0xFFFF;

        public static bool TryRead(string text, out ulong high, out ulong low)
        {
            high = low = 0;
            if (TryRead4(text, 0, out var v4))
            {
                low = Mapped | v4;
                return true;
            }

            var groups = new ushort[Groups];
            var count = 0;
            var gap = -1;                                   // where "::" is
            var at = 0;
            if (text.StartsWith("::", StringComparison.Ordinal))
            {
                gap = 0;
                at = 2;
            }

            while (at < text.Length)
            {
                if (count <= Groups - 2 && TryRead4(text, at, out v4))
                {
                    groups[count++] = (ushort)(v4 >> 16);
                    groups[count++] = (ushort)v4;
                    break;
                }

                if (count == Groups || !TryReadGroup(text, ref at, out groups[count]))
                    return false;
                count++;
                if (at == text.Length)
                    break;
                // A colon, and behind it another group or a second colon.
                if (text[at++] != ':' || at == text.Length)
                    return false;
                if (text[at] != ':')
                    continue;
                if (gap >= 0)
                    return false;
                gap = count;
                at++;
            }

            // The gap stands for one group at the least.
            if (gap < 0 ? count != Groups : count == Groups)
                return false;
            for (var i = 0; i < Groups; i++)
            {
                var from = gap < 0 || i < gap ? i : i - (Groups - count);
                var group = from >= (gap < 0 || i < gap ? 0 : gap) && from < count ? groups[from] : 0UL;
                if (i < Groups / 2)
                    high = high << 16 | group;
                else
                    low = low << 16 | group;
            }

            return true;
        }

        public static string Write(ulong high, ulong low)
        {
            if (IsV4(high, low))
                return Part(low, 24) + "." + Part(low, 16) + "." + Part(low, 8) + "." + Part(low, 0);
            // The first of the longest runs of zeros is left out, if it is longer than one.
            var gap = -1;
            var most = 1;
            for (var i = 0; i < Groups; i++)
            {
                var length = 0;
                while (i + length < Groups && GroupOf(high, low, i + length) == 0)
                    length++;
                if (length > most)
                {
                    most = length;
                    gap = i;
                }

                i += length;
            }

            var text = string.Empty;
            for (var i = 0; i < Groups; i++)
            {
                if (i == gap)
                {
                    text += "::";
                    i += most - 1;
                    continue;
                }

                if (text.Length != 0 && text[text.Length - 1] != ':')
                    text += ":";
                text += GroupOf(high, low, i).ToString("x");
            }

            return text;
        }

        private static string Part(ulong low, int shift) => ((low >> shift) & 0xFF).ToString();

        private static ulong GroupOf(ulong high, ulong low, int index) => ((index < Groups / 2 ? high : low) >> (48 - (index % 4 * 16))) & 0xFFFF;

        // Four numbers without zeros in front, which some would read as octal.
        private static bool TryRead4(string text, int at, out uint address)
        {
            address = 0;
            for (var part = 0; part < 4; part++)
            {
                if (part != 0 && (at >= text.Length || text[at++] != '.'))
                    return false;
                var start = at;
                var value = 0;
                for (; at < text.Length && at - start < 3 && text[at] >= '0' && text[at] <= '9'; at++)
                    value = value * 10 + text[at] - '0';
                if (at == start || value > 255 || (at - start > 1 && text[start] == '0'))
                    return false;
                address = address << 8 | (uint)value;
            }

            return at == text.Length;
        }

        private static bool TryReadGroup(string text, ref int at, out ushort group)
        {
            var value = 0;
            var start = at;
            for (; at < text.Length && at - start < 4; at++)
            {
                var digit = text[at] switch
                {
                    >= '0' and <= '9' => text[at] - '0',
                    >= 'a' and <= 'f' => text[at] - 'a' + 10,
                    >= 'A' and <= 'F' => text[at] - 'A' + 10,
                    _ => -1,
                };
                if (digit < 0)
                    break;
                value = value << 4 | digit;
            }

            group = (ushort)value;
            return at != start;
        }
    }
}
