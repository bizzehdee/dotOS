#nullable enable
using System;

namespace DotKernel.Drivers.Fs
{
    /// <summary>Little-endian numbers in bytes from a disk, at any address.</summary>
    internal static class Le
    {
        public static uint Read16(ReadOnlySpan<byte> bytes, int at) => (uint)(bytes[at] | bytes[at + 1] << 8);

        public static uint Read32(ReadOnlySpan<byte> bytes, int at) => Read16(bytes, at) | Read16(bytes, at + 2) << 16;

        public static void Write16(Span<byte> bytes, int at, uint value)
        {
            bytes[at] = (byte)value;
            bytes[at + 1] = (byte)(value >> 8);
        }

        public static void Write32(Span<byte> bytes, int at, uint value)
        {
            Write16(bytes, at, value);
            Write16(bytes, at + 2, value >> 16);
        }
    }
}
