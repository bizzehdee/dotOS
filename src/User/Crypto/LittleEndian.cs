#nullable enable

using System;

namespace DotKernel.Crypto
{
    internal static class LittleEndian
    {
        public static uint Read32(ReadOnlySpan<byte> from) => from[0] | (uint)from[1] << 8 | (uint)from[2] << 16 | (uint)from[3] << 24;

        public static ulong Read64(ReadOnlySpan<byte> from) => Read32(from) | (ulong)Read32(from.Slice(4)) << 32;

        public static void Write32(Span<byte> to, uint value)
        {
            to[0] = (byte)value;
            to[1] = (byte)(value >> 8);
            to[2] = (byte)(value >> 16);
            to[3] = (byte)(value >> 24);
        }

        public static void Write64(Span<byte> to, ulong value)
        {
            Write32(to, (uint)value);
            Write32(to.Slice(4), (uint)(value >> 32));
        }
    }
}
