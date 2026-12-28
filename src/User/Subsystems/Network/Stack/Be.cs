#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>Numbers as the network has them, the highest byte first.</summary>
    internal static class Be
    {
        public static ushort Read16(ReadOnlySpan<byte> from) => (ushort)((from[0] << 8) | from[1]);

        public static uint Read32(ReadOnlySpan<byte> from) => ((uint)from[0] << 24) | ((uint)from[1] << 16) | ((uint)from[2] << 8) | from[3];

        public static void Write16(Span<byte> to, int value)
        {
            to[0] = (byte)(value >> 8);
            to[1] = (byte)value;
        }

        public static void Write32(Span<byte> to, uint value)
        {
            Write16(to, (int)(value >> 16));
            Write16(to.Slice(2), (int)(value & 0xFFFF));
        }
    }
}
