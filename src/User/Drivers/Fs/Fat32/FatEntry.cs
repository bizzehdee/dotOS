#nullable enable
using System;

namespace DotOS.Drivers.Fs.Fat32
{
    /// <summary>A directory's entry (#76) as it was read: untrusted, but for its place.</summary>
    internal sealed class FatEntry
    {
        /// <summary>Of each entry, and of each part of a long name.</summary>
        public const int Bytes = 32;

        /// <summary>Where it says which parts of the short name are shown in small letters.</summary>
        public const int SmallLettersAt = 12;

        public const byte ReadOnly = 1;
        public const byte Label = 8;
        public const byte Directory = 16;
        public const byte Archive = 32;

        /// <summary>What a part of a long name has for attributes, in the low six bits.</summary>
        public const byte LongName = 15;

        /// <summary>The characters in each part of a long name.</summary>
        public const int PartLength = 13;

        private const byte LastPart = 0x40;

        /// <summary>Its bytes; the short name first.</summary>
        public byte[] Raw { get; } = new byte[Bytes];

        /// <summary>Its long name, or else its short one; empty when neither is a name.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Its short name, by which it is also found.</summary>
        public string ShortName { get; set; } = string.Empty;

        /// <summary>The first of the directory's 32-byte places that it takes, and its short entry's, the last.</summary>
        public uint FirstSlot { get; set; }

        public uint Slot { get; set; }

        /// <summary>Where the short entry is on the volume.</summary>
        public ulong At { get; set; }

        public bool IsDirectory => (Raw[11] & Directory) != 0;

        public uint FirstCluster => ClusterOf(Raw);

        public uint Length => Le.Read32(Raw, 28);

        public ulong Created => FatTime.FromFat(Le.Read16(Raw, 16), Le.Read16(Raw, 14), Raw[13]);

        public ulong Modified => FatTime.FromFat(Le.Read16(Raw, 24), Le.Read16(Raw, 22));

        public bool IsCalled(string name) => Name.Length != 0 && FatName.AreSame(Name.AsSpan(), name.AsSpan()) || ShortName.Length != 0 && FatName.AreSame(ShortName.AsSpan(), name.AsSpan());

        public static uint ClusterOf(ReadOnlySpan<byte> raw) => (Le.Read16(raw, 20) << 16 | Le.Read16(raw, 26)) & 0x0FFF_FFFF;

        public static void SetCluster(Span<byte> raw, uint cluster)
        {
            Le.Write16(raw, 20, cluster >> 16);
            Le.Write16(raw, 26, cluster);
        }

        public static void SetCreated(Span<byte> raw, ulong time)
        {
            FatTime.ToFat(time, out var date, out var clock, out var hundredths);
            raw[13] = hundredths;
            Le.Write16(raw, 14, clock);
            Le.Write16(raw, 16, date);
        }

        /// <summary>It was written then, and so also accessed.</summary>
        public static void SetModified(Span<byte> raw, ulong time)
        {
            FatTime.ToFat(time, out var date, out var clock, out _);
            Le.Write16(raw, 18, date);
            Le.Write16(raw, 22, clock);
            Le.Write16(raw, 24, date);
        }

        /// <summary>How many parts a long name takes.</summary>
        public static int Parts(string name) => (name.Length + PartLength - 1) / PartLength;

        /// <summary>Part <paramref name="number"/>, from 1, of a long name; on the volume the last comes first.</summary>
        public static void WritePart(Span<byte> raw, string name, int number, byte checksum)
        {
            raw.Clear();
            raw[0] = (byte)(number == Parts(name) ? number | LastPart : number);
            raw[11] = LongName;
            raw[13] = checksum;
            for (var i = 0; i < PartLength; i++)
            {
                var at = (number - 1) * PartLength + i;
                Le.Write16(raw, PlaceOf(i), at < name.Length ? name[at] : at == name.Length ? 0u : 0xFFFF);
            }
        }

        /// <summary>The number of a part of a long name, and whether it is the last.</summary>
        public static int NumberOf(ReadOnlySpan<byte> raw, out bool isLast)
        {
            isLast = (raw[0] & LastPart) != 0;
            return raw[0] & ~LastPart;
        }

        public static char Character(ReadOnlySpan<byte> raw, int index) => (char)Le.Read16(raw, PlaceOf(index));

        private static int PlaceOf(int index) => index < 5 ? 1 + 2 * index : index < 11 ? 14 + 2 * (index - 5) : 28 + 2 * (index - 11);
    }
}
