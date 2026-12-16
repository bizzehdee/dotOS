namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// Writes the NativeFormat encodings the kernel reads (dotnet/runtime v11.0.1, Common/Internal/NativeFormat):
/// unsigned integers of 1 to 5 bytes, and sparse arrays as blocks of 16 entries, each a binary tree of
/// tree nodes (bit 0: first child follows; bit 1: second child at a forward delta, in the bits above) and
/// leaves (an entry's index in its block, shifted left by 2). The tree shape follows the reader's rules
/// rather than reproducing ILC's writer byte for byte; the runtime scenario checks ILC's own output.
/// </summary>
public static class NativeFormatWriter
{
    private const int BlockSize = 16;

    public static byte[] Unsigned(uint value)
    {
        if (value < 128)
            return [(byte)(value << 1)];
        if (value < 128 * 128)
            return [(byte)((value << 2) | 1), (byte)(value >> 6)];
        if (value < 128 * 128 * 128)
            return [(byte)((value << 3) | 3), (byte)(value >> 5), (byte)(value >> 13)];
        if (value < 128 * 128 * 128 * 128)
            return [(byte)((value << 4) | 7), (byte)(value >> 4), (byte)(value >> 12), (byte)(value >> 20)];
        return [0x0F, (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
    }

    /// <summary>
    /// An array with `count` slots; `entries` maps the present indices to their payload bytes. Every block
    /// of 16 must hold at least one entry (the reader has no empty-block form to test here).
    /// </summary>
    public static byte[] Array(int count, IReadOnlyDictionary<int, byte[]> entries)
    {
        var blocks = new List<byte[]>();
        for (var start = 0; start < count; start += BlockSize)
            blocks.Add(Encode(entries, start, 4) ?? throw new ArgumentException($"Block at {start} is empty."));

        // Block offsets are relative to the start of the offset table, which the blocks follow.
        foreach (var entrySize in new[] { 0, 1, 2 })
        {
            var width = 1 << entrySize;
            var tableSize = width * blocks.Count;
            var offsets = new List<long>();
            long position = tableSize;
            foreach (var block in blocks)
            {
                offsets.Add(position);
                position += block.Length;
            }

            if (entrySize < 2 && offsets[^1] >= 1L << (8 * width))
                continue;

            var output = new List<byte>(Unsigned((uint)(count << 2 | entrySize)));
            foreach (var offset in offsets)
            {
                for (var b = 0; b < width; b++)
                    output.Add((byte)(offset >> (8 * b)));
            }

            foreach (var block in blocks)
                output.AddRange(block);
            return output.ToArray();
        }

        throw new InvalidOperationException("Unreachable.");
    }

    // The subtree for indices [start, start + 2^depth).
    private static byte[]? Encode(IReadOnlyDictionary<int, byte[]> entries, int start, int depth)
    {
        var size = 1 << depth;
        var present = entries.Keys.Where(k => k >= start && k < start + size).OrderBy(k => k).ToList();
        if (present.Count == 0)
            return null;
        if (present.Count == 1)
            return [.. Unsigned((uint)(present[0] % BlockSize) << 2), .. entries[present[0]]];

        byte[]? first;
        byte[]? second;
        if (depth == 1)
        {
            // Both children present: the reader ends its walk and takes the payload directly.
            first = entries[start];
            second = entries[start + 1];
        }
        else
        {
            first = Encode(entries, start, depth - 1);
            second = Encode(entries, start + size / 2, depth - 1);
        }

        var firstBytes = first ?? [];
        if (second == null)
            return [.. Unsigned(1), .. firstBytes];

        // The delta from this node to the second child covers this node's own encoding, whose length
        // depends on the delta: grow it until it is stable.
        var headerLength = 1;
        while (true)
        {
            var delta = (uint)(headerLength + firstBytes.Length);
            var value = (first != null ? 1u : 0u) | 2u | (delta << 2);
            var header = Unsigned(value);
            if (header.Length == headerLength)
                return [.. header, .. firstBytes, .. second];
            headerLength = header.Length;
        }
    }
}
