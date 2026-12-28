#nullable enable
using System;

namespace DotKernel.Drivers.Net.UsbNet
{
    /// <summary>How an NCM function wants its blocks (#87; NCM 1.0 §6.2.1).</summary>
    internal readonly struct BlockLimits
    {
        public const int Bytes = 28;

        private const int LeastAlignment = 4;

        /// <param name="said">What it answered, of at least <see cref="Bytes"/>.</param>
        public BlockLimits(ReadOnlySpan<byte> said)
        {
            MostIn = Read32(said, 4);
            MostOut = Read32(said, 16);
            Divisor = Read16(said, 20) == 0 ? 1 : Read16(said, 20);
            Remainder = Read16(said, 22) % Divisor;
            var alignment = Read16(said, 24);
            TableAlignment = alignment < LeastAlignment || (alignment & (alignment - 1)) != 0 ? LeastAlignment : alignment;
            MostFrames = Read16(said, 26);
        }

        /// <summary>The most bytes in a block, from it and to it.</summary>
        public uint MostIn { get; }

        public uint MostOut { get; }

        /// <summary>Where what is behind a frame's Ethernet header is to be: the remainder of its place by the divisor.</summary>
        public int Divisor { get; }

        public int Remainder { get; }

        public int TableAlignment { get; }

        /// <summary>In a block to it; 0 when there is no limit.</summary>
        public int MostFrames { get; }

        public static int Read16(ReadOnlySpan<byte> from, int at) => from[at] | from[at + 1] << 8;

        public static uint Read32(ReadOnlySpan<byte> from, int at) => (uint)Read16(from, at) | (uint)Read16(from, at + 2) << 16;
    }
}
