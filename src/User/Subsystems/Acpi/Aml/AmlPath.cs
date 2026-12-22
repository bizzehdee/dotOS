#nullable enable
using System.Collections.Generic;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>
    /// A name as code spells it: from the root or some scopes up, then segments of four characters. A single segment with no
    /// prefix is searched for in the enclosing scopes too.
    /// </summary>
    internal sealed class AmlPath
    {
        public const int SegmentBytes = 4;

        private AmlPath(bool fromRoot, int parents, uint[] segments)
        {
            IsFromRoot = fromRoot;
            Parents = parents;
            Segments = segments;
        }

        public bool IsFromRoot { get; }

        public int Parents { get; }

        public uint[] Segments { get; }

        public bool IsSearched => !IsFromRoot && Parents == 0 && Segments.Length == 1;

        /// <summary>Reads a NameString at <paramref name="at"/>, before <paramref name="end"/>; null when it is not one.</summary>
        public static AmlPath? Read(byte[] code, ref int at, int end)
        {
            var fromRoot = false;
            var parents = 0;
            if (at < end && code[at] == '\\')
            {
                fromRoot = true;
                at++;
            }
            else
            {
                while (at < end && code[at] == '^')
                {
                    parents++;
                    at++;
                }
            }

            if (at >= end)
                return null;
            var count = 1;
            if (code[at] == AmlOp.NullName)
            {
                count = 0;
                at++;
            }
            else if (code[at] == AmlOp.DualNamePrefix)
            {
                count = 2;
                at++;
            }
            else if (code[at] == AmlOp.MultiNamePrefix)
            {
                if (at + 1 >= end)
                    return null;
                count = code[at + 1];
                at += 2;
            }

            if (count * SegmentBytes > end - at)
                return null;
            var segments = new uint[count];
            for (var i = 0; i < count; i++, at += SegmentBytes)
            {
                if (!TrySegment(code, at, out segments[i]))
                    return null;
            }

            return new AmlPath(fromRoot, parents, segments);
        }

        /// <summary>The one segment at <paramref name="at"/>, as a field list has it; null when it is not one.</summary>
        public static AmlPath? ReadSegment(byte[] code, int at, int end) =>
            end - at >= SegmentBytes && TrySegment(code, at, out var segment) ? new AmlPath(false, 0, new[] { segment }) : null;

        /// <summary>Reads a name written as text, such as <c>\_SB.PCI0</c>; null when it is not one.</summary>
        public static AmlPath? Parse(string text)
        {
            var at = 0;
            var fromRoot = text.Length > 0 && text[0] == '\\';
            if (fromRoot)
                at++;
            var parents = 0;
            while (!fromRoot && at < text.Length && text[at] == '^')
            {
                parents++;
                at++;
            }

            var segments = new List<uint>();
            while (at < text.Length)
            {
                var bytes = new byte[SegmentBytes];
                var length = 0;
                while (at < text.Length && text[at] != '.')
                {
                    if (length == SegmentBytes)
                        return null;
                    bytes[length++] = (byte)text[at++];
                }

                if (length == 0)
                    return null;
                while (length < SegmentBytes)
                    bytes[length++] = (byte)'_';
                if (!TrySegment(bytes, 0, out var segment))
                    return null;
                segments.Add(segment);
                if (at < text.Length && ++at == text.Length)
                    return null;
            }

            return new AmlPath(fromRoot, parents, segments.ToArray());
        }

        public static uint Segment(string name) => (uint)(name[0] | name[1] << 8 | name[2] << 16 | name[3] << 24);

        public static string Text(uint segment) =>
            new string(new[] { (char)(segment & 0xFF), (char)(segment >> 8 & 0xFF), (char)(segment >> 16 & 0xFF), (char)(segment >> 24) });

        /// <summary>Whether a name can start with this byte: a lead character or a prefix.</summary>
        public static bool IsStart(byte value) =>
            IsLead(value) || value == '\\' || value == '^' || value == AmlOp.DualNamePrefix || value == AmlOp.MultiNamePrefix;

        private static bool TrySegment(byte[] code, int at, out uint segment)
        {
            segment = 0;
            for (var i = 0; i < SegmentBytes; i++)
            {
                var value = code[at + i];
                if (!IsLead(value) && (i == 0 || value < '0' || value > '9'))
                    return false;
                segment |= (uint)value << (8 * i);
            }

            return true;
        }

        private static bool IsLead(byte value) => (value >= 'A' && value <= 'Z') || value == '_';
    }
}
