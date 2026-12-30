namespace DotKernel.Tests.Analyzers.Gui;

/// <summary>Writes small TrueType files, as the OpenType specification describes the tables, for tests that have to know every point.</summary>
internal sealed class FontBuilder
{
    public const int UnitsPerEm = 1024;

    private readonly List<byte[]> _glyphs = [];
    private readonly List<int> _advances = [];
    private readonly List<(int Character, int Glyph)> _characters = [];
    private readonly List<(int Left, int Right, int Value)> _pairs = [];

    public bool IsLongMap { get; init; }

    /// <summary>The first one is for characters that the font does not have.</summary>
    public int Add(int character, int advance, byte[] glyph)
    {
        _glyphs.Add(glyph);
        _advances.Add(advance);
        if (character != 0)
            _characters.Add((character, _glyphs.Count - 1));
        return _glyphs.Count - 1;
    }

    public void Pair(int left, int right, int value) => _pairs.Add((left, right, value));

    /// <summary>Contours of points, each with whether it is on the curve.</summary>
    public static byte[] Simple(params (int X, int Y, bool IsOn)[][] contours)
    {
        List<byte> bytes = [];
        Short(bytes, contours.Length);
        for (var i = 0; i < 4; i++)
            Short(bytes, 0);
        var end = -1;
        foreach (var contour in contours)
            Short(bytes, end += contour.Length);
        Short(bytes, 0);
        var points = contours.SelectMany(contour => contour).ToList();
        bytes.AddRange(points.Select(point => (byte)(point.IsOn ? 1 : 0)));
        var before = 0;
        foreach (var point in points)
        {
            Short(bytes, point.X - before);
            before = point.X;
        }

        before = 0;
        foreach (var point in points)
        {
            Short(bytes, point.Y - before);
            before = point.Y;
        }

        return [.. bytes];
    }

    /// <summary>Parts: flags beside the one for more parts, a glyph, and the words that follow it.</summary>
    public static byte[] Composite(params (int Flags, int Glyph, int[] Words)[] parts)
    {
        List<byte> bytes = [];
        Short(bytes, -1);
        for (var i = 0; i < 4; i++)
            Short(bytes, 0);
        for (var i = 0; i < parts.Length; i++)
        {
            Short(bytes, parts[i].Flags | 1 | (i < parts.Length - 1 ? 0x20 : 0));
            Short(bytes, parts[i].Glyph);
            foreach (var word in parts[i].Words)
                Short(bytes, word);
        }

        return [.. bytes];
    }

    public byte[] Build()
    {
        List<byte> head = [], hhea = [], hmtx = [], maxp = [], loca = [], glyf = [], kern = [];
        Long(head, 0x00010000);
        Long(head, 0);
        Long(head, 0);
        Long(head, 0x5F0F3CF5);
        Short(head, 0);
        Short(head, UnitsPerEm);
        head.AddRange(new byte[30]);
        Short(head, 1);
        Short(head, 0);
        Long(hhea, 0x00010000);
        Short(hhea, 768);
        Short(hhea, -256);
        Short(hhea, 0);
        hhea.AddRange(new byte[24]);
        Short(hhea, _glyphs.Count);
        Long(maxp, 0x00005000);
        Short(maxp, _glyphs.Count);
        for (var i = 0; i < _glyphs.Count; i++)
        {
            Short(hmtx, _advances[i]);
            Short(hmtx, 0);
            Long(loca, glyf.Count);
            glyf.AddRange(_glyphs[i]);
            while (glyf.Count % 4 != 0)
                glyf.Add(0);
        }

        Long(loca, glyf.Count);
        Short(kern, 0);
        Short(kern, 1);
        Short(kern, 0);
        Short(kern, 14 + (6 * _pairs.Count));
        Short(kern, 1);
        Short(kern, _pairs.Count);
        for (var i = 0; i < 3; i++)
            Short(kern, 0);
        foreach (var (left, right, value) in _pairs.OrderBy(pair => pair.Left).ThenBy(pair => pair.Right))
        {
            Short(kern, left);
            Short(kern, right);
            Short(kern, value);
        }

        (string Tag, List<byte> Bytes)[] tables =
            [("cmap", Characters()), ("glyf", glyf), ("head", head), ("hhea", hhea), ("hmtx", hmtx), ("kern", kern), ("loca", loca), ("maxp", maxp)];
        List<byte> file = [];
        Long(file, 0x00010000);
        Short(file, tables.Length);
        for (var i = 0; i < 3; i++)
            Short(file, 0);
        var offset = 12 + (16 * tables.Length);
        foreach (var (tag, bytes) in tables)
        {
            file.AddRange(tag.Select(letter => (byte)letter));
            Long(file, 0);
            Long(file, offset);
            Long(file, bytes.Count);
            offset += bytes.Count;
        }

        foreach (var (_, bytes) in tables)
            file.AddRange(bytes);
        return [.. file];
    }

    // A segment for each character.
    private List<byte> Characters()
    {
        var sorted = _characters.OrderBy(one => one.Character).ToList();
        List<byte> bytes = [];
        Short(bytes, 0);
        Short(bytes, 1);
        Short(bytes, 3);
        Short(bytes, IsLongMap ? 10 : 1);
        Long(bytes, 12);
        if (IsLongMap)
        {
            Short(bytes, 12);
            Short(bytes, 0);
            Long(bytes, 16 + (12 * sorted.Count));
            Long(bytes, 0);
            Long(bytes, sorted.Count);
            foreach (var (character, glyph) in sorted)
            {
                Long(bytes, character);
                Long(bytes, character);
                Long(bytes, glyph);
            }

            return bytes;
        }

        sorted.Add((0xFFFF, 0));
        Short(bytes, 4);
        Short(bytes, 16 + (8 * sorted.Count));
        Short(bytes, 0);
        Short(bytes, 2 * sorted.Count);
        for (var i = 0; i < 3; i++)
            Short(bytes, 0);
        foreach (var (character, _) in sorted)
            Short(bytes, character);
        Short(bytes, 0);
        foreach (var (character, _) in sorted)
            Short(bytes, character);
        foreach (var (character, glyph) in sorted)
            Short(bytes, glyph - character);
        foreach (var _ in sorted)
            Short(bytes, 0);
        return bytes;
    }

    private static void Short(List<byte> bytes, int value)
    {
        bytes.Add((byte)(value >> 8));
        bytes.Add((byte)value);
    }

    private static void Long(List<byte> bytes, long value)
    {
        Short(bytes, (int)(value >> 16));
        Short(bytes, (int)value);
    }
}
