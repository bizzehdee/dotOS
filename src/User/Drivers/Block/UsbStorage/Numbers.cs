#nullable enable
using System;

namespace DotKernel.Drivers.Block.UsbStorage
{
    /// <summary>Numbers in commands and answers: the transport's have their low byte first, those of SCSI their high byte.</summary>
    internal static class Numbers
    {
        public static uint ReadLow(ReadOnlySpan<byte> bytes, int at) => (uint)(bytes[at] | bytes[at + 1] << 8 | bytes[at + 2] << 16 | bytes[at + 3] << 24);

        public static void WriteLow(Span<byte> bytes, int at, uint value)
        {
            for (var i = 0; i < 4; i++)
                bytes[at + i] = (byte)(value >> (8 * i));
        }

        public static ulong ReadHigh(ReadOnlySpan<byte> bytes, int at, int size)
        {
            ulong value = 0;
            for (var i = 0; i < size; i++)
                value = value << 8 | bytes[at + i];
            return value;
        }

        public static void WriteHigh(Span<byte> bytes, int at, int size, ulong value)
        {
            for (var i = size - 1; i >= 0; i--, value >>= 8)
                bytes[at + i] = (byte)value;
        }
    }
}
